import type { DayOfWeek, Money } from '@/api/model';

// Dates and times from the API are the branch's own, with no offset. They are formatted as they
// are, in UTC, so the server's time zone cannot move them.
const dateFormat = new Intl.DateTimeFormat('en-NZ', {
  weekday: 'long',
  day: 'numeric',
  month: 'long',
  year: 'numeric',
  timeZone: 'UTC',
});
const timeFormat = new Intl.DateTimeFormat('en-NZ', {
  hour: 'numeric',
  minute: '2-digit',
  timeZone: 'UTC',
});

/** `2027-03-02` as "Tuesday, 2 March 2027". */
export function formatDate(date: string): string {
  const [year, month, day] = date.split('-').map(Number);
  return dateFormat.format(new Date(Date.UTC(year ?? 0, (month ?? 1) - 1, day ?? 1)));
}

/** `07:00:00` as "7:00 am". */
export function formatTime(time: string): string {
  const [hours, minutes] = time.split(':').map(Number);
  return timeFormat.format(new Date(Date.UTC(2000, 0, 1, hours ?? 0, minutes ?? 0)));
}

/** The days of a week as a branch's hours are shown: Monday first. */
export const weekDays: DayOfWeek[] = [
  'Monday',
  'Tuesday',
  'Wednesday',
  'Thursday',
  'Friday',
  'Saturday',
  'Sunday',
];

/** A phone number as a tel: link wants it: digits, and a leading + if there is one. */
export function telHref(phone: string): string {
  return `tel:${phone.replace(/[^\d+]/g, '')}`;
}

/** The days of a week as JavaScript numbers them: Sunday is 0. */
const daysFromSunday: DayOfWeek[] = [
  'Sunday',
  'Monday',
  'Tuesday',
  'Wednesday',
  'Thursday',
  'Friday',
  'Saturday',
];

/** The day of the week of `2027-03-02`: "Tuesday". */
export function dayOfWeek(date: string): DayOfWeek {
  const [year, month, day] = date.split('-').map(Number);
  return daysFromSunday[new Date(Date.UTC(year ?? 0, (month ?? 1) - 1, day ?? 1)).getUTCDay()]!;
}

const moneyFormats = new Map<string, Intl.NumberFormat>();

/** `{ amount: "621.00", currency: "NZD" }` as "$621.00"; another currency carries its sign, such as "A$". */
export function formatMoney(money: Money): string {
  let format = moneyFormats.get(money.currency);
  if (!format) {
    format = new Intl.NumberFormat('en-NZ', { style: 'currency', currency: money.currency });
    moneyFormats.set(money.currency, format);
  }

  return format.format(Number(money.amount));
}

/**
 * The branch's own date and time of an instant the API gives at the branch's offset, such as
 * `2027-03-02T08:00:00+13:00`: `2027-03-02T08:00`, as a period is sent back.
 */
export function localPart(instant: string): string {
  return instant.slice(0, 16);
}

/** A branch-local `2027-03-02T08:00` as "Tuesday, 2 March 2027, 8:00 am". */
export function formatLocal(local: string): string {
  return `${formatDate(local.slice(0, 10))}, ${formatTime(local.slice(11, 16))}`;
}

/** How long a hire is charged for: "half a day", "1 day" or "3 days". */
export function formatChargeable(isHalfDay: boolean, days: number): string {
  if (isHalfDay) {
    return 'half a day';
  }

  return days === 1 ? '1 day' : `${days} days`;
}

const percentFormat = new Intl.NumberFormat('en-NZ', {
  style: 'percent',
  maximumFractionDigits: 2,
});

/** A rate as the API gives a tax rate, 0.15, as "15%". */
export function formatRate(rate: number): string {
  return percentFormat.format(rate);
}
