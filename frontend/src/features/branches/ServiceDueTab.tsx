import { useQueryClient } from '@tanstack/react-query';
import {
  App,
  Alert,
  Button,
  Form,
  Input,
  Modal,
  Select,
  Skeleton,
  Table,
  Tag,
  Typography,
} from 'antd';
import type { ColumnsType } from 'antd/es/table';
import { useRef, useState } from 'react';
import {
  getListServiceDueQueryKey,
  useBookService,
  useListServiceDue,
} from '../../api/endpoints/availability/availability';
import type { BranchResponse, ServiceDueItem } from '../../api/model';
import { describeError } from '../../app/errors';
import { formatCalendarDate, formatMinutes } from '../../app/format';
import { ApiError } from '../../app/http';
import { canManageBranch } from '../../app/permissions';
import { useSession } from '../../app/session';
import { useFormErrorHandler } from '../../app/useFormErrorHandler';
import { invalidateAvailability } from '../availability/availabilityCache';
import { addDays, todayAt } from '../availability/availabilityParams';
import { formatOrderTime } from '../orders/orderFormat';
import { addMinutes, describeDue } from './serviceFormat';

const withinOptions = [0, 14, 30, 60].map((days) => ({
  value: days,
  label: days === 0 ? 'Due now' : `Due now or within ${days} days`,
}));

const blockLabels = { UnderRepair: 'Under repair', OnRent: 'On rent' } as const;

/**
 * The branch's units due for service (M19), most overdue first. Staff of the branch read the list;
 * admins and the region's manager book a service from it.
 */
export function ServiceDueTab({ branch }: { branch: BranchResponse }) {
  const me = useSession();
  const [within, setWithin] = useState(14);
  const [booking, setBooking] = useState<ServiceDueItem | null>(null);
  const due = useListServiceDue(
    branch.id,
    { within },
    { query: { meta: { handlesErrors: true } } },
  );
  const canBook = canManageBranch(me, branch);

  const columns: ColumnsType<ServiceDueItem> = [
    { title: 'Unit', dataIndex: 'assetTag', key: 'unit' },
    { title: 'Product', dataIndex: 'productName', key: 'product' },
    {
      title: 'Last service',
      key: 'last',
      render: (_, item) => formatCalendarDate(item.lastService),
    },
    { title: 'Due', key: 'due', render: (_, item) => formatCalendarDate(item.dueOn) },
    {
      title: 'Status',
      key: 'status',
      render: (_, item) => (
        <>
          <Tag color={item.daysOverdue > 0 ? 'red' : item.daysOverdue === 0 ? 'gold' : 'default'}>
            {describeDue(item.daysOverdue)}
          </Tag>
          {item.scheduledAt && <Tag color="blue">Booked {formatOrderTime(item.scheduledAt)}</Tag>}
          {item.unavailable && <Tag>{blockLabels[item.unavailable]}</Tag>}
        </>
      ),
    },
    ...(canBook
      ? [
          {
            title: '',
            key: 'book',
            render: (_: unknown, item: ServiceDueItem) => (
              <Button
                size="small"
                disabled={item.unavailable === 'UnderRepair'}
                onClick={() => setBooking(item)}
              >
                Book service
              </Button>
            ),
          },
        ]
      : []),
  ];

  return (
    <>
      <Select
        aria-label="Which units"
        value={within}
        options={withinOptions}
        onChange={setWithin}
        style={{ width: 240, marginBottom: 16 }}
      />
      {due.isPending ? (
        <Skeleton active />
      ) : due.isError ? (
        <Alert type="error" showIcon title={describeError(due.error).title} />
      ) : due.data.length === 0 ? (
        <Typography.Paragraph>No units are due for service.</Typography.Paragraph>
      ) : (
        <Table<ServiceDueItem>
          rowKey="assetId"
          size="small"
          columns={columns}
          dataSource={due.data}
          pagination={false}
        />
      )}
      {booking && <ServiceModal branch={branch} unit={booking} onClose={() => setBooking(null)} />}
    </>
  );
}

interface ServiceValues {
  startAt: string;
  endAt: string;
  note: string;
}

/**
 * Books one unit's service from one time to another on the branch's clock. It starts tomorrow at
 * 8 am and lasts the product's usual service time; the API says if that is taken.
 */
function ServiceModal({
  branch,
  unit,
  onClose,
}: {
  branch: BranchResponse;
  unit: ServiceDueItem;
  onClose: () => void;
}) {
  const [form] = Form.useForm<ServiceValues>();
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const handleFormError = useFormErrorHandler(form);
  const idempotencyKey = useRef<string | null>(null);
  const start = `${addDays(todayAt(branch.timeZoneId), 1)}T08:00`;
  const book = useBookService({
    mutation: {
      meta: { handlesErrors: true },
      onSuccess: () => {
        void invalidateAvailability(queryClient);
        void queryClient.invalidateQueries({ queryKey: getListServiceDueQueryKey(branch.id) });
        notification.success({ title: `Service of ${unit.assetTag} booked.` });
        onClose();
      },
      onError: (error) => {
        if (error instanceof ApiError) {
          idempotencyKey.current = null;
        }

        if (error instanceof ApiError && error.code === 'CONFLICT') {
          form.setFields([{ name: 'startAt', errors: [error.problem.detail ?? error.message] }]);
          return;
        }

        handleFormError(error);
      },
    },
  });

  return (
    <Modal
      open
      title={`Book a service of ${unit.assetTag}`}
      okText="Book"
      confirmLoading={book.isPending}
      onOk={() => form.submit()}
      onCancel={onClose}
      destroyOnHidden
    >
      <Typography.Paragraph type="secondary">
        {`Times are on the branch's clock (${branch.timeZoneId}). A service usually takes ${formatMinutes(unit.serviceMinutes)}. The unit cannot be held or hired while it lasts.`}
      </Typography.Paragraph>
      <Form<ServiceValues>
        form={form}
        layout="vertical"
        initialValues={{
          startAt: start,
          endAt: addMinutes(start, unit.serviceMinutes),
          note: '',
        }}
        onFinish={(values) => {
          idempotencyKey.current ??= crypto.randomUUID();
          book.mutate({
            id: unit.assetId,
            data: {
              startAt: values.startAt,
              endAt: values.endAt,
              note: values.note.trim() === '' ? null : values.note.trim(),
            },
            headers: { 'Idempotency-Key': idempotencyKey.current },
          });
        }}
      >
        <Form.Item
          label="Starts"
          name="startAt"
          rules={[{ required: true, message: 'Choose when it starts.' }]}
        >
          <Input type="datetime-local" />
        </Form.Item>
        <Form.Item
          label="Ends"
          name="endAt"
          dependencies={['startAt']}
          rules={[
            { required: true, message: 'Choose when it ends.' },
            ({ getFieldValue }) => ({
              validator: (_, value: string | undefined) =>
                !value || !getFieldValue('startAt') || value > getFieldValue('startAt')
                  ? Promise.resolve()
                  : Promise.reject(new Error('End after the start.')),
            }),
          ]}
        >
          <Input type="datetime-local" />
        </Form.Item>
        <Form.Item
          label="Note"
          name="note"
          rules={[{ max: 200, message: 'Use at most 200 characters.' }]}
        >
          <Input maxLength={200} showCount placeholder="Scheduled service" />
        </Form.Item>
      </Form>
    </Modal>
  );
}
