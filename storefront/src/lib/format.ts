import type { DayOfWeek } from '@/api/model';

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
