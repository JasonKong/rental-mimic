import { Button, Descriptions, Flex, Skeleton, Table, Typography } from 'antd';
import { Link, useParams } from 'react-router';
import { useGetOrderCreditNotes } from '../../api/endpoints/orders/orders';
import type { CreditNoteLine } from '../../api/model';
import { ErrorResult, NotFoundPage } from '../../app/ErrorPages';
import { readId } from '../../app/listParams';
import { formatMoney } from '../quotes/quoteFormat';
import { formatOrderTime } from './orderFormat';
import { printStyles } from './printStyles';

/** One credit note (M21), as it was issued. Print it from the browser, like the invoice. */
export function CreditNotePage() {
  const params = useParams();
  const id = readId(params.id ?? null);
  const noteId = readId(params.creditNoteId ?? null);
  if (id === undefined || noteId === undefined) {
    return <NotFoundPage />;
  }

  return <CreditNote orderId={id} noteId={noteId} />;
}

function CreditNote({ orderId, noteId }: { orderId: number; noteId: number }) {
  const notes = useGetOrderCreditNotes(orderId, { query: { meta: { handlesErrors: true } } });
  if (notes.isPending) {
    return <Skeleton active />;
  }

  if (notes.isError) {
    return <ErrorResult error={notes.error} />;
  }

  const note = notes.data.notes.find((n) => n.id === noteId);
  if (note === undefined) {
    return <NotFoundPage />;
  }

  return (
    <article aria-label={`Credit note ${note.number}`}>
      <style>{printStyles}</style>
      <Flex justify="space-between" align="center" className="invoice-actions">
        <Link to={`/orders/${orderId}/invoice`}>Back to the invoice</Link>
        <Button onClick={() => window.print()}>Print</Button>
      </Flex>
      <Typography.Title level={3}>Credit note {note.number}</Typography.Title>
      <Descriptions
        size="small"
        column={{ xs: 1, md: 2 }}
        items={[
          { key: 'issued', label: 'Issued', children: formatOrderTime(note.issuedAt) },
          { key: 'invoice', label: 'Invoice', children: note.invoiceNumber },
          { key: 'order', label: 'Order', children: note.orderNumber },
          {
            key: 'customer',
            label: 'Customer',
            children: `${note.customerCode} ${note.customerName}`,
          },
          { key: 'branch', label: 'Branch', children: `${note.branchCode} ${note.branchName}` },
          { key: 'reason', label: 'Reason', children: note.reason },
        ]}
      />
      <Table<CreditNoteLine>
        size="small"
        pagination={false}
        rowKey={(line) => `${line.kind}-${line.index}`}
        style={{ marginTop: 16 }}
        dataSource={note.lines}
        columns={[
          { title: 'Credited', dataIndex: 'description' },
          { title: 'Before tax', align: 'right', render: (_, l) => formatMoney(l.net) },
        ]}
      />
      <Descriptions
        size="small"
        column={1}
        style={{ marginTop: 16, maxWidth: 420 }}
        items={[
          { key: 'hireNet', label: 'Hire before tax', children: formatMoney(note.hireNet) },
          {
            key: 'hireTax',
            label: `Hire tax (${Math.round(note.taxRate * 10000) / 100}%)`,
            children: formatMoney(note.hireTax),
          },
          {
            key: 'chargesNet',
            label: 'Charges before tax',
            children: formatMoney(note.chargesNet),
          },
          { key: 'chargesTax', label: 'Charges tax', children: formatMoney(note.chargesTax) },
          {
            key: 'total',
            label: <strong>Total credited</strong>,
            children: <strong>{formatMoney(note.total)}</strong>,
          },
        ]}
      />
    </article>
  );
}
