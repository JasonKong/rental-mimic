import { Descriptions, Table, Tag, Typography } from 'antd';
import type { QuoteLine, QuoteResponse } from '../../api/model';
import { formatRate } from '../../app/format';
import { describeTime, describeUnit, formatMoney } from './quoteFormat';

/** A priced line as a quote and an order both show it. */
export type PricedLine = Pick<
  QuoteLine,
  | 'productId'
  | 'sku'
  | 'productName'
  | 'quantity'
  | 'isHalfDay'
  | 'chargeableDays'
  | 'units'
  | 'rentalCharge'
  | 'minimumCharge'
  | 'minimumChargeApplied'
  | 'gross'
  | 'discount'
  | 'net'
>;

/** The totals of a quote or an order. */
export type PriceTotalsOf = Pick<
  QuoteResponse,
  'gross' | 'discount' | 'subtotal' | 'tax' | 'total' | 'taxRate'
>;

/** Each line's working: the chargeable time, how it was charged, and its amounts, as the API sent them. */
export function PricedLinesTable({ lines }: { lines: PricedLine[] }) {
  return (
    <Table<PricedLine>
      rowKey="productId"
      size="small"
      pagination={false}
      scroll={{ x: 'max-content' }}
      dataSource={lines}
      columns={[
        {
          key: 'product',
          title: 'Product',
          render: (_, line) => `${line.sku} ${line.productName}`,
        },
        { key: 'quantity', title: 'Qty', dataIndex: 'quantity', align: 'right' },
        { key: 'time', title: 'Chargeable time', render: (_, line) => describeTime(line) },
        {
          key: 'units',
          title: 'Charged as',
          render: (_, line) => line.units.map(describeUnit).join(', '),
        },
        {
          key: 'rental',
          title: 'Rental charge (each)',
          align: 'right',
          render: (_, line) => line.rentalCharge.amount,
        },
        {
          key: 'minimum',
          title: 'Minimum charge (each)',
          align: 'right',
          render: (_, line) => (
            <>
              {line.minimumChargeApplied && <Tag color="orange">Applied</Tag>}
              {line.minimumCharge.amount}
            </>
          ),
        },
        { key: 'gross', title: 'Gross', align: 'right', render: (_, line) => line.gross.amount },
        {
          key: 'discount',
          title: 'Discount',
          align: 'right',
          render: (_, line) => line.discount.amount,
        },
        { key: 'net', title: 'Net', align: 'right', render: (_, line) => line.net.amount },
      ]}
    />
  );
}

/** Gross, discount, subtotal, tax and total, as the API sent them: the page does no arithmetic. */
export function PriceTotals({ totals }: { totals: PriceTotalsOf }) {
  return (
    <Descriptions
      bordered
      size="small"
      column={1}
      style={{ maxWidth: 360, alignSelf: 'flex-end' }}
      items={[
        { key: 'gross', label: 'Gross', children: formatMoney(totals.gross) },
        { key: 'discount', label: 'Discount', children: formatMoney(totals.discount) },
        { key: 'subtotal', label: 'Subtotal', children: formatMoney(totals.subtotal) },
        {
          key: 'tax',
          label: `Tax at ${formatRate(totals.taxRate)}`,
          children: formatMoney(totals.tax),
        },
        {
          key: 'total',
          label: 'Total',
          children: <Typography.Text strong>{formatMoney(totals.total)}</Typography.Text>,
        },
      ]}
    />
  );
}
