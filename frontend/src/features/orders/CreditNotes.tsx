import { useQueryClient } from '@tanstack/react-query';
import { Button, Form, Input, InputNumber, Modal, Skeleton, Alert, Table, Typography } from 'antd';
import { App } from 'antd';
import { useRef, useState } from 'react';
import { Link } from 'react-router';
import {
  getGetOrderCreditNotesQueryKey,
  getGetOrderDebitNotesQueryKey,
  getGetOrderInvoiceQueryKey,
  useGetOrderCreditNotes,
  useIssueCreditNote,
} from '../../api/endpoints/orders/orders';
import type { CreditableLine, CreditNoteResponse, CreditNotesResponse } from '../../api/model';
import { describeError } from '../../app/errors';
import { useIdempotencyKeys } from '../../app/idempotency';
import { useFormErrorHandler } from '../../app/useFormErrorHandler';
import { formatMoney } from '../quotes/quoteFormat';
import { ReversalDialog } from './DebitNotes';
import { refreshSettlement } from './orderCache';
import { formatOrderTime } from './orderFormat';

const maxReasonLength = 200;

/**
 * An invoice's credit notes (M21), newest first, with a link to each printable note. A region
 * manager or an admin issues one: an amount before tax off one or more lines, with a reason. The
 * API calculates the tax and the total and refuses more than a line has left.
 */
export function CreditNotesSection({ orderId }: { orderId: number }) {
  const notes = useGetOrderCreditNotes(orderId, { query: { meta: { handlesErrors: true } } });
  const [issuing, setIssuing] = useState(false);
  const [reversing, setReversing] = useState<CreditNoteResponse | null>(null);

  if (notes.isPending) {
    return <Skeleton active paragraph={{ rows: 2 }} />;
  }

  if (notes.isError) {
    return <Alert type="error" showIcon title={describeError(notes.error).title} />;
  }

  const data = notes.data;
  const canIssue = data.canIssue && data.lines.some((line) => Number(line.remaining.amount) > 0);
  if (data.notes.length === 0 && !canIssue) {
    return null;
  }

  return (
    <section aria-label="Credit notes" className="invoice-actions" style={{ marginTop: 24 }}>
      <Typography.Title level={4}>Credit notes</Typography.Title>
      {data.notes.length > 0 && (
        <Table<CreditNoteResponse>
          size="small"
          pagination={false}
          rowKey="id"
          dataSource={data.notes}
          scroll={{ x: 'max-content' }}
          columns={[
            {
              title: 'Number',
              render: (_, note) => (
                <Link to={`/orders/${orderId}/credit-notes/${note.id}`}>{note.number}</Link>
              ),
            },
            { title: 'Issued', render: (_, note) => formatOrderTime(note.issuedAt) },
            { title: 'By', render: (_, note) => note.issuedByName ?? '' },
            { title: 'Reason', dataIndex: 'reason' },
            { title: 'Total', align: 'right', render: (_, note) => formatMoney(note.total) },
            {
              title: '',
              key: 'reversal',
              render: (_, note) =>
                note.reversedByNumber !== null ? (
                  `Taken back by ${note.reversedByNumber}`
                ) : note.id === data.reversibleId ? (
                  <Button size="small" onClick={() => setReversing(note)}>
                    Take back
                  </Button>
                ) : null,
            },
          ]}
        />
      )}
      {canIssue && (
        <Button style={{ marginTop: 12 }} onClick={() => setIssuing(true)}>
          Issue credit note
        </Button>
      )}
      {issuing && <IssueDialog orderId={orderId} notes={data} onClose={() => setIssuing(false)} />}
      {reversing !== null && (
        <ReversalDialog
          orderId={orderId}
          note={reversing}
          version={data.version}
          onClose={() => setReversing(null)}
        />
      )}
    </section>
  );
}

interface IssueValues {
  reason: string;
  amounts?: Record<string, number | null>;
}

const lineKey = (line: CreditableLine) => `${line.kind}-${line.index}`;

function IssueDialog({
  orderId,
  notes,
  onClose,
}: {
  orderId: number;
  notes: CreditNotesResponse;
  onClose: () => void;
}) {
  const [form] = Form.useForm<IssueValues>();
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const keys = useIdempotencyKeys();
  const handleError = useFormErrorHandler(form);
  // The API names a refused line by its place among those sent.
  const sent = useRef<string[]>([]);
  const lines = notes.lines.filter((line) => Number(line.remaining.amount) > 0);
  const issue = useIssueCreditNote({
    mutation: {
      meta: { handlesErrors: true },
      onSuccess: (settlement) => {
        keys.settle();
        void refreshSettlement(queryClient, orderId, settlement);
        void queryClient.invalidateQueries({ queryKey: getGetOrderCreditNotesQueryKey(orderId) });
        void queryClient.invalidateQueries({ queryKey: getGetOrderDebitNotesQueryKey(orderId) });
        void queryClient.invalidateQueries({ queryKey: getGetOrderInvoiceQueryKey(orderId) });
        notification.success({ title: 'Credit note issued.' });
        onClose();
      },
      onError: (error) => {
        keys.settle(error);
        // What is left, or the order's version, may have changed: read it again.
        void queryClient.invalidateQueries({ queryKey: getGetOrderCreditNotesQueryKey(orderId) });
        handleError(error, {
          mapField: (name) =>
            name[0] === 'lines' && typeof name[1] === 'number'
              ? ['amounts', sent.current[name[1]] ?? '']
              : name,
        });
      },
    },
  });

  return (
    <Modal
      open
      title="Issue a credit note"
      okText="Issue credit note"
      cancelText="Cancel"
      confirmLoading={issue.isPending}
      onOk={() => form.submit()}
      onCancel={onClose}
      destroyOnHidden
    >
      <p>
        Enter what to take off each line, before tax. A credit note cannot be changed or removed.
      </p>
      <Form
        form={form}
        layout="vertical"
        onFinish={(values) => {
          const chosen = lines.flatMap((line) => {
            const amount = values.amounts?.[lineKey(line)];
            return amount == null ? [] : [{ line, amount }];
          });
          if (chosen.length === 0) {
            notification.warning({ title: 'Enter an amount on at least one line.' });
            return;
          }

          sent.current = chosen.map(({ line }) => lineKey(line));
          const data = {
            reason: values.reason.trim(),
            lines: chosen.map(({ line, amount }) => ({
              kind: line.kind,
              index: line.index,
              amount,
            })),
          };
          issue.mutate({
            id: orderId,
            data,
            headers: {
              'If-Match': `"${notes.version}"`,
              'Idempotency-Key': keys.keyFor({ version: notes.version, data }),
            },
          });
        }}
      >
        {lines.map((line) => (
          <Form.Item
            key={lineKey(line)}
            label={`${line.description} (${formatMoney(line.remaining)} left)`}
            name={['amounts', lineKey(line)]}
          >
            <InputNumber min={0.01} precision={2} style={{ width: '100%' }} />
          </Form.Item>
        ))}
        <Form.Item
          label="Reason"
          name="reason"
          rules={[
            { required: true, whitespace: true, message: 'Say why the money is taken back.' },
            { max: maxReasonLength, message: `Use up to ${maxReasonLength} characters.` },
          ]}
        >
          <Input.TextArea rows={2} maxLength={maxReasonLength} showCount />
        </Form.Item>
      </Form>
    </Modal>
  );
}
