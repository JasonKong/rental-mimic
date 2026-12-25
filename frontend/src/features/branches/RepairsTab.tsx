import {
  App,
  Alert,
  Button,
  Form,
  Input,
  InputNumber,
  Modal,
  Popconfirm,
  Radio,
  Segmented,
  Select,
  Space,
  Skeleton,
  Table,
  Tag,
  Typography,
} from 'antd';
import type { ColumnsType } from 'antd/es/table';
import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { Link } from 'react-router';
import {
  useCancelRepair,
  useCloseRepair,
  useListBranchRepairs,
  useStartRepair,
  useUpdateRepair,
} from '../../api/endpoints/catalogue/catalogue';
import type {
  BranchResponse,
  RepairLine,
  RepairOutcome,
  RepairResponse,
  RepairStatus,
} from '../../api/model';
import { describeError } from '../../app/errors';
import { ApiError } from '../../app/http';
import { canManageBranch, canWorkAt } from '../../app/permissions';
import { useSession } from '../../app/session';
import { useFormErrorHandler } from '../../app/useFormErrorHandler';
import { formatOrderTime } from '../orders/orderFormat';
import { refreshAfterRepair } from './repairCache';

const pageSize = 20;

/** The API's outcome is nullable only while a repair is open. */
type Outcome = NonNullable<RepairOutcome>;

const nothing: Record<RepairStatus, string> = {
  Open: 'No units are under repair.',
  Scheduled: 'No repairs are booked.',
  Closed: 'No repairs have been closed.',
  Cancelled: 'No repairs have been cancelled.',
};

const lineKinds: { value: RepairLine['kind']; label: string }[] = [
  { value: 'Part', label: 'Part' },
  { value: 'Labour', label: 'Labour' },
];

const outcomeLabels: Record<Outcome, string> = { Repaired: 'Repaired', Retired: 'Retired' };

/** A cost as the API sent it, with its currency; display only. */
function formatCost(repair: RepairResponse): string {
  return repair.cost === null ? 'Not recorded' : `${repair.currency} ${repair.cost.toFixed(2)}`;
}

function describeDays(days: number): string {
  return days === 0 ? 'Opened today' : days === 1 ? '1 day' : `${days} days`;
}

/**
 * The branch's repairs (M20): the open ones, oldest first, and the closed ones. Staff of the
 * branch close a repair as repaired; region managers and admins may also retire the unit.
 */
export function RepairsTab({ branch }: { branch: BranchResponse }) {
  const me = useSession();
  const [status, setStatus] = useState<RepairStatus>('Open');
  const [page, setPage] = useState(1);
  const [closing, setClosing] = useState<RepairResponse | null>(null);
  const [naming, setNaming] = useState<RepairResponse | null>(null);
  const repairs = useListBranchRepairs(
    branch.id,
    { status, page, pageSize },
    { query: { meta: { handlesErrors: true } } },
  );
  const canClose = canWorkAt(me, branch);

  const unit = (repair: RepairResponse) => repair.assetTag;
  const common: ColumnsType<RepairResponse> = [
    { title: 'Unit', key: 'unit', render: (_, repair) => unit(repair) },
    { title: 'Product', dataIndex: 'productName', key: 'product' },
    { title: 'What is wrong', dataIndex: 'description', key: 'description' },
    {
      title: 'Outside repairer',
      key: 'repairer',
      render: (_, r) =>
        r.repairer === null
          ? null
          : r.repairerReference === null
            ? r.repairer
            : `${r.repairer} (${r.repairerReference})`,
    },
    {
      title: 'Order',
      key: 'order',
      render: (_, repair) =>
        repair.orderId === null ? null : <Link to={`/orders/${repair.orderId}`}>Order</Link>,
    },
  ];
  const columns: ColumnsType<RepairResponse> =
    status === 'Scheduled'
      ? [
          ...common,
          {
            title: 'Starts',
            key: 'starts',
            render: (_, r) => r.scheduledStartAt && formatOrderTime(r.scheduledStartAt),
          },
          { title: 'Days', dataIndex: 'scheduledDays', key: 'scheduledDays' },
          ...(canClose
            ? [
                {
                  title: '',
                  key: 'act',
                  render: (_: unknown, repair: RepairResponse) => <BookedActions repair={repair} />,
                },
              ]
            : []),
        ]
      : status === 'Cancelled'
        ? [
            ...common,
            {
              title: 'Cancelled',
              key: 'cancelled',
              render: (_, r) => r.closedAt && formatOrderTime(r.closedAt),
            },
          ]
        : status === 'Open'
          ? [
              ...common,
              { title: 'Opened', key: 'opened', render: (_, r) => formatOrderTime(r.openedAt) },
              { title: 'Open for', key: 'days', render: (_, r) => describeDays(r.daysOpen) },
              ...(canClose
                ? [
                    {
                      title: '',
                      key: 'close',
                      render: (_: unknown, repair: RepairResponse) => (
                        <Space>
                          <Button size="small" onClick={() => setNaming(repair)}>
                            Repairer
                          </Button>
                          <Button size="small" onClick={() => setClosing(repair)}>
                            Close repair
                          </Button>
                        </Space>
                      ),
                    },
                  ]
                : []),
            ]
          : [
              ...common,
              {
                title: 'Outcome',
                key: 'outcome',
                render: (_, r) =>
                  r.outcome && (
                    <Tag color={r.outcome === 'Retired' ? 'default' : 'green'}>
                      {outcomeLabels[r.outcome]}
                    </Tag>
                  ),
              },
              { title: 'Cost', key: 'cost', render: (_, r) => formatCost(r) },
              {
                title: 'Closed',
                key: 'closed',
                render: (_, r) => r.closedAt && formatOrderTime(r.closedAt),
              },
              { title: 'Out for', key: 'days', render: (_, r) => describeDays(r.daysOpen) },
              { title: 'Note', dataIndex: 'closingNote', key: 'note' },
            ];

  return (
    <>
      <Segmented<RepairStatus>
        aria-label="Which repairs"
        value={status}
        options={[
          { value: 'Open', label: 'Open' },
          { value: 'Scheduled', label: 'Booked' },
          { value: 'Closed', label: 'Closed' },
          { value: 'Cancelled', label: 'Cancelled' },
        ]}
        onChange={(next) => {
          setStatus(next);
          setPage(1);
        }}
        style={{ marginBottom: 16 }}
      />
      {repairs.isPending ? (
        <Skeleton active />
      ) : repairs.isError ? (
        <Alert type="error" showIcon title={describeError(repairs.error).title} />
      ) : repairs.data.total === 0 ? (
        <Typography.Paragraph>{nothing[status]}</Typography.Paragraph>
      ) : (
        <Table<RepairResponse>
          rowKey="id"
          size="small"
          columns={columns}
          dataSource={repairs.data.items}
          pagination={{
            current: repairs.data.page,
            pageSize: repairs.data.pageSize,
            total: repairs.data.total,
            showSizeChanger: false,
            hideOnSinglePage: true,
            onChange: setPage,
          }}
        />
      )}
      {naming && <RepairerModal repair={naming} onClose={() => setNaming(null)} />}
      {closing && (
        <CloseRepairModal
          branch={branch}
          repair={closing}
          canRetire={canManageBranch(me, branch)}
          onClose={() => setClosing(null)}
        />
      )}
    </>
  );
}

interface CloseValues {
  outcome: Outcome;
  cost: number | null;
  note: string;
  lines?: RepairLine[];
}

/** Closes one repair as repaired, or retires the unit, with what it cost and a note. */
function CloseRepairModal({
  repair,
  canRetire,
  onClose,
}: {
  branch: BranchResponse;
  repair: RepairResponse;
  canRetire: boolean;
  onClose: () => void;
}) {
  const [form] = Form.useForm<CloseValues>();
  const chosen = Form.useWatch('outcome', form);
  const lines = Form.useWatch('lines', form);
  const itemised = (lines?.length ?? 0) > 0;
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const handleFormError = useFormErrorHandler(form);
  const close = useCloseRepair({
    mutation: {
      meta: { handlesErrors: true },
      onSuccess: (saved) => {
        void refreshAfterRepair(queryClient);
        notification.success({
          title:
            saved.outcome === 'Retired'
              ? `${saved.assetTag} is retired.`
              : `${saved.assetTag} is back in service.`,
        });
        onClose();
      },
      onError: (error) => {
        if (error instanceof ApiError && error.code === 'STALE_VERSION') {
          notification.warning({
            title: 'Someone else changed this repair.',
            description: 'The list now shows the current repair.',
          });
          void refreshAfterRepair(queryClient);
          onClose();
          return;
        }

        handleFormError(error);
      },
    },
  });

  return (
    <Modal
      open
      title={`Close the repair of ${repair.assetTag}`}
      okText="Close repair"
      okButtonProps={{ danger: chosen === 'Retired' }}
      confirmLoading={close.isPending}
      onOk={() => form.submit()}
      onCancel={onClose}
      destroyOnHidden
    >
      <Typography.Paragraph type="secondary">{repair.description}</Typography.Paragraph>
      <Form<CloseValues>
        form={form}
        layout="vertical"
        initialValues={{ outcome: 'Repaired', cost: null, note: '' }}
        onFinish={(values) =>
          close.mutate({
            id: repair.id,
            data: {
              outcome: values.outcome,
              cost: values.lines?.length ? null : values.cost,
              ...(values.lines?.length ? { lines: values.lines } : {}),
              note: values.note.trim() === '' ? null : values.note.trim(),
            },
            headers: { 'If-Match': `"${repair.version}"` },
          })
        }
      >
        <Form.Item label="Outcome" name="outcome">
          <Radio.Group
            options={[
              { value: 'Repaired', label: 'Repaired: back in service' },
              {
                value: 'Retired',
                label: 'Not worth repairing: retire the unit',
                disabled: !canRetire,
              },
            ]}
          />
        </Form.Item>
        {chosen === 'Retired' && (
          <Alert
            type="warning"
            showIcon
            title="Retired is final: a retired asset cannot go back into service."
            style={{ marginBottom: 16 }}
          />
        )}
        <Form.List name="lines">
          {(fields, { add, remove }) => (
            <>
              {fields.map((field) => (
                <Space key={field.key} align="start" wrap>
                  <Form.Item label="Kind" name={[field.name, 'kind']}>
                    <Select options={lineKinds} style={{ width: 100 }} />
                  </Form.Item>
                  <Form.Item
                    label="Item"
                    name={[field.name, 'description']}
                    rules={[{ required: true, whitespace: true, message: 'Say what it is.' }]}
                  >
                    <Input maxLength={100} />
                  </Form.Item>
                  <Form.Item
                    label="Quantity"
                    name={[field.name, 'quantity']}
                    rules={[{ required: true, message: 'Enter the quantity.' }]}
                  >
                    <InputNumber min={0.01} max={1_000} precision={2} style={{ width: 90 }} />
                  </Form.Item>
                  <Form.Item
                    label={`Unit cost (${repair.currency})`}
                    name={[field.name, 'unitCost']}
                    rules={[{ required: true, message: 'Enter the cost.' }]}
                  >
                    <InputNumber min={0} max={1_000_000} precision={2} style={{ width: 120 }} />
                  </Form.Item>
                  <Button type="link" onClick={() => remove(field.name)}>
                    Remove line
                  </Button>
                </Space>
              ))}
              <Form.Item>
                <Button onClick={() => add({ kind: 'Part', quantity: 1 })}>
                  Add part or labour
                </Button>
              </Form.Item>
            </>
          )}
        </Form.List>
        {itemised ? (
          <Typography.Paragraph type="secondary">
            The cost is the sum of the lines, before tax.
          </Typography.Paragraph>
        ) : (
          <Form.Item
            label={`Cost (${repair.currency}, before tax)`}
            name="cost"
            rules={[
              {
                type: 'number',
                min: 0,
                max: 1_000_000,
                message: 'Use an amount from 0 to 1000000.',
              },
            ]}
          >
            <InputNumber min={0} max={1_000_000} precision={2} style={{ width: 200 }} />
          </Form.Item>
        )}
        <Form.Item
          label="Note"
          name="note"
          rules={[{ max: 500, message: 'Use at most 500 characters.' }]}
        >
          <Input.TextArea maxLength={500} showCount rows={3} />
        </Form.Item>
      </Form>
    </Modal>
  );
}

/** Names the outside repairer of an open repair, with their reference (M22). */
function RepairerModal({ repair, onClose }: { repair: RepairResponse; onClose: () => void }) {
  const [form] = Form.useForm<{ repairer: string; repairerReference: string }>();
  const queryClient = useQueryClient();
  const handleFormError = useFormErrorHandler(form);
  const update = useUpdateRepair({
    mutation: {
      meta: { handlesErrors: true },
      onSuccess: () => {
        void refreshAfterRepair(queryClient);
        onClose();
      },
      onError: (error) => handleFormError(error),
    },
  });

  return (
    <Modal
      open
      title={`Outside repairer of ${repair.assetTag}`}
      okText="Save"
      confirmLoading={update.isPending}
      onOk={() => form.submit()}
      onCancel={onClose}
      destroyOnHidden
    >
      <Form
        form={form}
        layout="vertical"
        initialValues={{
          repairer: repair.repairer ?? '',
          repairerReference: repair.repairerReference ?? '',
        }}
        onFinish={(values) =>
          update.mutate({
            id: repair.id,
            data: {
              description: repair.description,
              repairer: values.repairer.trim() || null,
              repairerReference: values.repairerReference.trim() || null,
            },
            headers: { 'If-Match': `"${repair.version}"` },
          })
        }
      >
        <Form.Item label="Repairer" name="repairer">
          <Input maxLength={100} />
        </Form.Item>
        <Form.Item label="Their reference" name="repairerReference">
          <Input maxLength={100} />
        </Form.Item>
      </Form>
    </Modal>
  );
}

/** Starts a booked repair, which puts the unit under repair, or cancels it (M22). */
function BookedActions({ repair }: { repair: RepairResponse }) {
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const options = (title: string) => ({
    mutation: {
      meta: { handlesErrors: true },
      onSuccess: () => {
        void refreshAfterRepair(queryClient);
        notification.success({ title });
      },
      onError: (error: ApiError) => {
        void refreshAfterRepair(queryClient);
        notification.warning({
          title: error.message,
          description: error.problem.detail ?? undefined,
        });
      },
    },
  });
  const start = useStartRepair(options(`${repair.assetTag} is under repair.`));
  const cancel = useCancelRepair(options(`The repair of ${repair.assetTag} is cancelled.`));
  const request = { id: repair.id, headers: { 'If-Match': `"${repair.version}"` } };

  return (
    <Space>
      <Button size="small" loading={start.isPending} onClick={() => start.mutate(request)}>
        Start
      </Button>
      <Popconfirm
        title="Cancel this booked repair?"
        okText="Cancel the repair"
        cancelText="Keep it"
        onConfirm={() => cancel.mutate(request)}
      >
        <Button size="small" danger loading={cancel.isPending}>
          Cancel
        </Button>
      </Popconfirm>
    </Space>
  );
}
