import { Descriptions, Flex, Table, Tag, Typography } from 'antd';
import { Link } from 'react-router';
import type { QuoteLine, QuotePriceList, QuoteResponse } from '../../api/model';
import { formatRate } from '../../app/format';
import { describeRate, describeTime, describeUnit, formatMoney } from './quoteFormat';

/** The list a line was priced from, as a quote and an order both name it. */
export type LinePriceList = Pick<QuotePriceList, 'id' | 'name' | 'validFrom' | 'customerId'>;

/** A priced line as a quote and an order both show it. */
export type PricedLine = Pick<
  QuoteLine,
  | 'productId'
  | 'sku'
  | 'productName'
  | 'quantity'
  | 'isHalfDay'
  | 'chargeableDays'
  | 'rate'
  | 'units'
  | 'rentalCharge'
  | 'minimumCharge'
  | 'minimumChargeApplied'
  | 'gross'
  | 'discount'
  | 'net'
> & { priceList: LinePriceList };

/** The rate that gave a line's charge, when it is not the standard one (M9). */
export function RateTag({ rate }: { rate: QuoteLine['rate'] }) {
  const name = describeRate(rate);
  return name === null ? null : <Tag color="blue">{name}</Tag>;
}

/** The totals of a quote or an order. */
export type PriceTotalsOf = Pick<
  QuoteResponse,
  'gross' | 'discount' | 'subtotal' | 'tax' | 'total' | 'taxRate'
>;

/**
 * Each line's working: its price list, the chargeable time, how it was charged, and its amounts,
 * as the API sent them. A line from the customer's own list says why it has no discount (M9).
 */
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
          // The working is wide enough to scroll sideways on a laptop: the product stays put.
          fixed: 'left',
          render: (_, line) => `${line.sku} ${line.productName}`,
        },
        { key: 'quantity', title: 'Qty', dataIndex: 'quantity', align: 'right' },
        {
          key: 'priceList',
          title: 'Price list',
          render: (_, line) => (
            <Flex vertical align="flex-start" gap={2}>
              <Link to={`/price-lists/${line.priceList.id}`}>{line.priceList.name}</Link>
              {line.priceList.customerId !== null && <Tag>Own rates</Tag>}
            </Flex>
          ),
        },
        { key: 'time', title: 'Chargeable time', render: (_, line) => describeTime(line) },
        {
          key: 'units',
          title: 'Charged as',
          render: (_, line) => (
            <>
              <RateTag rate={line.rate} />
              {line.units.map(describeUnit).join(', ')}
            </>
          ),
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
          render: (_, line) =>
            line.priceList.customerId === null ? (
              line.discount.amount
            ) : (
              <>
                {line.discount.amount}
                <br />
                <Typography.Text
                  type="secondary"
                  style={{
                    display: 'inline-block',
                    maxWidth: 160,
                    fontSize: 12,
                    whiteSpace: 'normal',
                  }}
                >
                  None on the customer&apos;s own rates
                </Typography.Text>
              </>
            ),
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
