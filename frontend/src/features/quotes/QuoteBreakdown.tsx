import { Descriptions, Flex } from 'antd';
import type { QuoteResponse } from '../../api/model';
import { formatCalendarDate, formatInstant, formatPercent } from '../../app/format';
import { PricedLinesTable, PriceTotals } from './PriceTables';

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
      <PricedLinesTable lines={quote.lines} />
      <PriceTotals totals={quote} />
    </Flex>
  );
}
