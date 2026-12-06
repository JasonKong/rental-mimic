import { Descriptions, Flex, Table, Tag, Typography } from 'antd';
import type { QuoteLine, QuoteResponse } from '../../api/model';
import { formatCalendarDate, formatInstant, formatPercent, formatRate } from '../../app/format';
import { describeTime, describeUnit, formatMoney } from './quoteFormat';

/**
 * A quote and its working, as staff will see it on orders. Every amount is the API's, shown as
 * it was sent: the page does no arithmetic.
 */
export function QuoteBreakdown({ quote, timeZone }: { quote: QuoteResponse; timeZone?: string }) {
  const when = (instant: string) => (timeZone ? formatInstant(instant, timeZone) : instant);
  return (
    <Flex vertical gap="middle">
      <Descriptions
        size="small"
        column={{ xs: 1, md: 2 }}
        items={[
          {
            key: 'priceList',
            label: 'Price list',
            children: `${quote.priceList.name}, from ${formatCalendarDate(quote.priceList.validFrom)}`,
          },
          {
            key: 'customer',
            label: 'Customer',
            children:
              quote.customerCode === null
                ? 'None, so no discount'
                : `${quote.customerCode} ${quote.customerName}, ${formatPercent(quote.discountPercent)} discount`,
          },
          { key: 'pickup', label: 'Pickup', children: when(quote.pickupAt) },
          { key: 'return', label: 'Return', children: when(quote.returnAt) },
        ]}
      />
      <Table<QuoteLine>
        rowKey="productId"
        size="small"
        pagination={false}
        scroll={{ x: 'max-content' }}
        dataSource={quote.lines}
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
      <Descriptions
        bordered
        size="small"
        column={1}
        style={{ maxWidth: 360, alignSelf: 'flex-end' }}
        items={[
          { key: 'gross', label: 'Gross', children: formatMoney(quote.gross) },
          { key: 'discount', label: 'Discount', children: formatMoney(quote.discount) },
          { key: 'subtotal', label: 'Subtotal', children: formatMoney(quote.subtotal) },
          {
            key: 'tax',
            label: `Tax at ${formatRate(quote.taxRate)}`,
            children: formatMoney(quote.tax),
          },
          {
            key: 'total',
            label: 'Total',
            children: <Typography.Text strong>{formatMoney(quote.total)}</Typography.Text>,
          },
        ]}
      />
    </Flex>
  );
}
