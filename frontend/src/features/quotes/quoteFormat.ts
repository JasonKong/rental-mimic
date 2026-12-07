import type { AppliedRate, ChargeUnit, Money, QuoteLine, QuoteUnit } from '../../api/model';

const unitNames: Record<ChargeUnit, [string, string]> = {
  HalfDay: ['half day', 'half days'],
  Day: ['day', 'days'],
  Week: ['week', 'weeks'],
  Month: ['month', 'months'],
  Weekend: ['weekend', 'weekends'],
  LongTermMonth: ['long-term month', 'long-term months'],
};

/** "2 × week at 640.00": the amounts are the API's, unchanged. */
export function describeUnit(unit: QuoteUnit): string {
  const [one, many] = unitNames[unit.unit];
  return `${unit.count} × ${unit.count === 1 ? one : many} at ${unit.rate.amount}`;
}

const rateNames: Record<AppliedRate, string | null> = {
  Standard: null,
  Weekend: 'Weekend rate',
  LongTerm: 'Long-term rate',
};

/** "Weekend rate" or "Long-term rate" when one of them gave the charge (M9); null for the standard rates. */
export function describeRate(rate: AppliedRate): string | null {
  return rateNames[rate];
}

/** "Half day", "1 day" or "9 days". */
export function describeTime(line: Pick<QuoteLine, 'isHalfDay' | 'chargeableDays'>): string {
  if (line.isHalfDay) {
    return 'Half day';
  }

  return `${line.chargeableDays} ${line.chargeableDays === 1 ? 'day' : 'days'}`;
}

/** "NZD 1234.50": the amount as the API sends it, with its currency. */
export function formatMoney(money: Money): string {
  return `${money.currency} ${money.amount}`;
}

const fieldNames: Record<string, string> = {
  branchId: 'Branch',
  customerId: 'Customer',
  pickupAt: 'Pickup',
  returnAt: 'Return',
  startAt: 'Pickup',
  endAt: 'Return',
  lines: 'Products',
  productId: 'Product',
  quantity: 'Quantity',
  notes: 'Notes',
};

/** Where a field error of a quote, an order or a hold belongs, for a list of problems. */
export function describeField(key: string): string {
  const line = /^lines\[(\d+)\]/.exec(key);
  if (line) {
    return `Line ${Number(line[1]) + 1}`;
  }

  return fieldNames[key] ?? key;
}
