import type { Currency } from '../../api/model';

/** An amount as the API sent it, with its currency: "NZD 540.00". Display only. */
export function formatAmount(currency: Currency, amount: string): string {
  return `${currency} ${amount}`;
}

/** A hired or available count of unit-days: at most two places. */
export const unitDays = new Intl.NumberFormat('en-NZ', {
  minimumFractionDigits: 2,
  maximumFractionDigits: 2,
});

/** "2027-03" as "Mar 2027". */
export function formatMonth(month: string): string {
  const [year, number] = month.split('-').map(Number);
  return new Intl.DateTimeFormat('en-NZ', {
    timeZone: 'UTC',
    month: 'short',
    year: 'numeric',
  }).format(new Date(Date.UTC(year ?? 1970, (number ?? 1) - 1, 1)));
}

export const ageBucketLabels = {
  Days0To7: '0 to 7 days',
  Days8To30: '8 to 30 days',
  Days31To60: '31 to 60 days',
  Over60: 'Over 60 days',
} as const;
