import { Alert, Button, Descriptions, Flex, Skeleton, Table, Typography } from 'antd';
import { Link, useParams } from 'react-router';
import { useGetOrderInvoice } from '../../api/endpoints/orders/orders';
import type { InvoiceCharge, InvoiceLine, Money } from '../../api/model';
import { ErrorResult, NotFoundPage } from '../../app/ErrorPages';
import { readId } from '../../app/listParams';
import { describeUnit } from '../quotes/quoteFormat';
import { formatOrderTime } from './orderFormat';
import { chargeTypeLabels } from './settlementFormat';

const printStyles = `
@media print {
  .ant-layout-sider, .ant-layout-header, .invoice-actions { display: none !important; }
  .ant-layout-content, .ant-card { padding: 0 !important; margin: 0 !important; border: 0 !important; box-shadow: none !important; }
}`;

/**
 * An order's invoice (M16), as it was issued: a copy, so later changes to the customer or the
 * price lists do not show here. Print it from the browser; the page hides the menus when printed.
 */
export function InvoicePage() {
  const id = readId(useParams().id ?? null);
  if (id === undefined) {
    return <NotFoundPage />;
  }

  return <Invoice id={id} />;
}

const money = (value: Money) => `${value.amount}`;

function Invoice({ id }: { id: number }) {
  const invoice = useGetOrderInvoice(id, { query: { meta: { handlesErrors: true } } });
  if (invoice.isPending) {
    return <Skeleton active />;
  }

  if (invoice.isError) {
    return <ErrorResult error={invoice.error} />;
  }

  const data = invoice.data;
  const adjustments: [string, Money][] = [
    ['Deposit paid online', data.depositApplied],
    ['Paid at the branch', data.paidAtBranch],
    ['Refunded at the branch', data.refundedAtBranch],
    ['Written off', data.writtenOff],
  ];
  return (
    <article aria-label={`Invoice ${data.number}`}>
      <style>{printStyles}</style>
      <Flex justify="space-between" align="center" className="invoice-actions">
        <Link to={`/orders/${id}`}>Back to the order</Link>
        <Button onClick={() => window.print()}>Print</Button>
      </Flex>
      <Typography.Title level={3}>Invoice {data.number}</Typography.Title>
      <Descriptions
        size="small"
        column={{ xs: 1, md: 2 }}
        items={[
          { key: 'issued', label: 'Issued', children: formatOrderTime(data.issuedAt) },
          { key: 'order', label: 'Order', children: data.orderNumber },
          {
            key: 'customer',
            label: 'Customer',
            children: `${data.customerCode} ${data.customerName}`,
          },
          { key: 'branch', label: 'Branch', children: `${data.branchCode} ${data.branchName}` },
        ]}
      />
      <Table<InvoiceLine>
        size="small"
        pagination={false}
        rowKey="sku"
        style={{ marginTop: 16 }}
        dataSource={data.lines}
        columns={[
          {
            title: 'Hire',
            render: (_, line) => (
              <>
                {line.quantity} × {line.name}
                <br />
                <Typography.Text type="secondary">
                  {line.working.map(describeUnit).join(', ')}
                  {line.units.length > 0 && `; units ${line.units.join(', ')}`}
                </Typography.Text>
              </>
            ),
          },
          {
            title: `Before discount (${data.currency})`,
            align: 'right',
            render: (_, l) => money(l.gross),
          },
          { title: 'Discount', align: 'right', render: (_, l) => money(l.discount) },
          { title: 'Net', align: 'right', render: (_, l) => money(l.net) },
        ]}
      />
      {data.charges.length > 0 && (
        <Table<InvoiceCharge>
          size="small"
          pagination={false}
          rowKey={(c) => `${c.type}-${c.description}`}
          style={{ marginTop: 16 }}
          dataSource={data.charges}
          columns={[
            {
              title: 'Charges',
              render: (_, c) =>
                `${chargeTypeLabels[c.type]}: ${c.description}${c.assetTag === null ? '' : ` (${c.assetTag})`}`,
            },
            { title: 'Before tax', align: 'right', render: (_, c) => money(c.net) },
            { title: 'Tax', align: 'right', render: (_, c) => money(c.tax) },
            { title: 'Total', align: 'right', render: (_, c) => money(c.total) },
          ]}
        />
      )}
      <Descriptions
        size="small"
        column={1}
        style={{ marginTop: 16, maxWidth: 420 }}
        items={[
          { key: 'subtotal', label: 'Hire before tax', children: money(data.subtotal) },
          {
            key: 'hireTax',
            label: `Hire tax (${Math.round(data.taxRate * 10000) / 100}%)`,
            children: money(data.hireTax),
          },
          { key: 'chargesNet', label: 'Charges before tax', children: money(data.chargesNet) },
          { key: 'chargesTax', label: 'Charges tax', children: money(data.chargesTax) },
          {
            key: 'total',
            label: <strong>Total ({data.currency})</strong>,
            children: <strong>{money(data.total)}</strong>,
          },
          ...adjustments
            .filter(([, value]) => Number(value.amount) !== 0)
            .map(([label, value]) => ({ key: label, label, children: money(value) })),
        ]}
      />
      {data.writeOffReason !== null && (
        <Alert
          type="info"
          showIcon
          style={{ marginTop: 16 }}
          title={`Written off: ${data.writeOffReason}`}
        />
      )}
    </article>
  );
}
