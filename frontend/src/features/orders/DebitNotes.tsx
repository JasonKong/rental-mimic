import { MinusCircleOutlined, PlusOutlined } from '@ant-design/icons';
import { useQueryClient, type QueryClient } from '@tanstack/react-query';
import {
  Alert,
  App,
  Button,
  Flex,
  Form,
  Input,
  InputNumber,
  Modal,
  Select,
  Skeleton,
  Table,
  Typography,
} from 'antd';
import { useState } from 'react';
import { Link } from 'react-router';
import {
  getGetOrderCreditNotesQueryKey,
  getGetOrderDebitNotesQueryKey,
  getGetOrderInvoiceQueryKey,
  useGetOrder,
  useGetOrderDebitNotes,
  useIssueDebitNote,
  useReverseCreditNote,
} from '../../api/endpoints/orders/orders';
import { ChargeType } from '../../api/model';
import type { CreditNoteResponse, DebitNoteResponse, SettlementResponse } from '../../api/model';
import { describeError } from '../../app/errors';
import { useIdempotencyKeys } from '../../app/idempotency';
import { useFormErrorHandler } from '../../app/useFormErrorHandler';
import { formatMoney } from '../quotes/quoteFormat';
import { refreshSettlement } from './orderCache';
import { formatOrderTime } from './orderFormat';
import { chargeTypeLabels, maxChargeAmount, maxChargeDescriptionLength } from './settlementFormat';

const maxReasonLength = 200;

/** After a debit note or a reversal: the settlement, and both lists of notes. */
function refreshNotes(queryClient: QueryClient, orderId: number, settlement: SettlementResponse) {
  void refreshSettlement(queryClient, orderId, settlement);
  void queryClient.invalidateQueries({ queryKey: getGetOrderCreditNotesQueryKey(orderId) });
  void queryClient.invalidateQueries({ queryKey: getGetOrderDebitNotesQueryKey(orderId) });
  void queryClient.invalidateQueries({ queryKey: getGetOrderInvoiceQueryKey(orderId) });
}

/**
 * An invoice's debit notes (M22), newest first, with a link to each printable note. A region
 * manager or an admin adds charges an invoice missed. The API calculates the tax and the total.
 */
export function DebitNotesSection({ orderId }: { orderId: number }) {
  const notes = useGetOrderDebitNotes(orderId, { query: { meta: { handlesErrors: true } } });
  const [issuing, setIssuing] = useState(false);

  if (notes.isPending) {
    return <Skeleton active paragraph={{ rows: 2 }} />;
  }

  if (notes.isError) {
    return <Alert type="error" showIcon title={describeError(notes.error).title} />;
  }

  const data = notes.data;
  if (data.notes.length === 0 && !data.canIssue) {
    return null;
  }

  return (
    <section aria-label="Debit notes" className="invoice-actions" style={{ marginTop: 24 }}>
      <Typography.Title level={4}>Debit notes</Typography.Title>
      {data.notes.length > 0 && (
        <Table<DebitNoteResponse>
          size="small"
          pagination={false}
          rowKey="id"
          dataSource={data.notes}
          scroll={{ x: 'max-content' }}
          columns={[
            {
              title: 'Number',
              render: (_, note) => (
                <Link to={`/orders/${orderId}/debit-notes/${note.id}`}>{note.number}</Link>
              ),
            },
            { title: 'Issued', render: (_, note) => formatOrderTime(note.issuedAt) },
            { title: 'By', render: (_, note) => note.issuedByName ?? '' },
            {
              title: 'Reason',
              render: (_, note) =>
                note.reversesNumber === null
                  ? note.reason
                  : `Takes back ${note.reversesNumber}: ${note.reason}`,
            },
            { title: 'Total', align: 'right', render: (_, note) => formatMoney(note.total) },
          ]}
        />
      )}
      {data.canIssue && (
        <Button style={{ marginTop: 12 }} onClick={() => setIssuing(true)}>
          Issue debit note
        </Button>
      )}
      {issuing && (
        <IssueDialog orderId={orderId} version={data.version} onClose={() => setIssuing(false)} />
      )}
    </section>
  );
}

interface IssueValues {
  reason: string;
  lines: {
    type: ChargeType;
    description: string;
    amount: number;
    assetId?: number | null;
  }[];
}

function IssueDialog({
  orderId,
  version,
  onClose,
}: {
  orderId: number;
  version: string;
  onClose: () => void;
}) {
  const [form] = Form.useForm<IssueValues>();
  const lines = Form.useWatch('lines', form);
  const order = useGetOrder(orderId);
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const keys = useIdempotencyKeys();
  const handleError = useFormErrorHandler(form);
  const units = (order.data?.lines ?? []).flatMap((line) =>
    line.assets.map((asset) => ({ value: asset.assetId, label: asset.assetTag })),
  );
  const issue = useIssueDebitNote({
    mutation: {
      meta: { handlesErrors: true },
      onSuccess: (settlement) => {
        keys.settle();
        refreshNotes(queryClient, orderId, settlement);
        notification.success({ title: 'Debit note issued.' });
        onClose();
      },
      onError: (error) => {
        keys.settle(error);
        void queryClient.invalidateQueries({ queryKey: getGetOrderDebitNotesQueryKey(orderId) });
        handleError(error);
      },
    },
  });

  return (
    <Modal
      open
      title="Issue a debit note"
      okText="Issue debit note"
      cancelText="Cancel"
      confirmLoading={issue.isPending}
      onOk={() => form.submit()}
      onCancel={onClose}
      destroyOnHidden
    >
      <p>Add charges the invoice missed, before tax. A debit note cannot be changed or removed.</p>
      <Form
        form={form}
        layout="vertical"
        initialValues={{ lines: [{ type: ChargeType.Damage }] }}
        onFinish={(values) => {
          const data = {
            reason: values.reason.trim(),
            lines: values.lines.map((line) => ({
              type: line.type,
              description: line.description.trim(),
              amount: line.amount,
              assetId: line.type === ChargeType.Damage ? (line.assetId ?? null) : null,
            })),
          };
          issue.mutate({
            id: orderId,
            data,
            headers: {
              'If-Match': `"${version}"`,
              'Idempotency-Key': keys.keyFor({ version, data }),
            },
          });
        }}
      >
        <Form.List name="lines">
          {(fields, { add, remove }) => (
            <>
              {fields.map((field) => (
                <Flex key={field.key} vertical>
                  <Form.Item label="Type" name={[field.name, 'type']}>
                    <Select
                      options={Object.values(ChargeType).map((value) => ({
                        value,
                        label: chargeTypeLabels[value],
                      }))}
                    />
                  </Form.Item>
                  <Form.Item
                    label="What it is for"
                    name={[field.name, 'description']}
                    rules={[{ required: true, whitespace: true, message: 'Say what it is for.' }]}
                  >
                    <Input maxLength={maxChargeDescriptionLength} />
                  </Form.Item>
                  <Form.Item
                    label="Amount before tax"
                    name={[field.name, 'amount']}
                    rules={[{ required: true, message: 'Enter the amount.' }]}
                  >
                    <InputNumber
                      min={0.01}
                      max={maxChargeAmount}
                      precision={2}
                      style={{ width: '100%' }}
                    />
                  </Form.Item>
                  {lines?.[field.name]?.type === ChargeType.Damage && (
                    <Form.Item label="Damaged unit (optional)" name={[field.name, 'assetId']}>
                      <Select allowClear options={units} />
                    </Form.Item>
                  )}
                  {fields.length > 1 && (
                    <Button
                      type="link"
                      icon={<MinusCircleOutlined />}
                      onClick={() => remove(field.name)}
                    >
                      Remove this line
                    </Button>
                  )}
                </Flex>
              ))}
              <Form.Item>
                <Button icon={<PlusOutlined />} onClick={() => add({ type: ChargeType.Other })}>
                  Add a line
                </Button>
              </Form.Item>
            </>
          )}
        </Form.List>
        <Form.Item
          label="Reason"
          name="reason"
          rules={[
            { required: true, whitespace: true, message: 'Say why the money is charged.' },
            { max: maxReasonLength, message: `Use up to ${maxReasonLength} characters.` },
          ]}
        >
          <Input.TextArea rows={2} maxLength={maxReasonLength} showCount />
        </Form.Item>
      </Form>
    </Modal>
  );
}

/** Takes back the latest credit note that still counts, with a reason (M22). */
export function ReversalDialog({
  orderId,
  note,
  version,
  onClose,
}: {
  orderId: number;
  note: CreditNoteResponse;
  version: string;
  onClose: () => void;
}) {
  const [form] = Form.useForm<{ reason: string }>();
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const keys = useIdempotencyKeys();
  const handleError = useFormErrorHandler(form);
  const reverse = useReverseCreditNote({
    mutation: {
      meta: { handlesErrors: true },
      onSuccess: (settlement) => {
        keys.settle();
        refreshNotes(queryClient, orderId, settlement);
        notification.success({ title: 'Credit note taken back.' });
        onClose();
      },
      onError: (error) => {
        keys.settle(error);
        void queryClient.invalidateQueries({ queryKey: getGetOrderCreditNotesQueryKey(orderId) });
        handleError(error);
      },
    },
  });

  return (
    <Modal
      open
      title={`Take back ${note.number}`}
      okText="Take it back"
      cancelText="Cancel"
      confirmLoading={reverse.isPending}
      onOk={() => form.submit()}
      onCancel={onClose}
      destroyOnHidden
    >
      <p>
        A debit note of {formatMoney(note.total)} cancels this credit note. Both stay on the record.
      </p>
      <Form
        form={form}
        layout="vertical"
        onFinish={({ reason }) => {
          const data = { reason: reason.trim() };
          reverse.mutate({
            id: orderId,
            creditNoteId: note.id,
            data,
            headers: {
              'If-Match': `"${version}"`,
              'Idempotency-Key': keys.keyFor({ version, note: note.id, data }),
            },
          });
        }}
      >
        <Form.Item
          label="Reason"
          name="reason"
          rules={[
            { required: true, whitespace: true, message: 'Say why it is taken back.' },
            { max: maxReasonLength, message: `Use up to ${maxReasonLength} characters.` },
          ]}
        >
          <Input.TextArea rows={2} maxLength={maxReasonLength} showCount />
        </Form.Item>
      </Form>
    </Modal>
  );
}
