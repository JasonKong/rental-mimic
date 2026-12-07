import type { BookingKind, TimelineBooking } from '../../api/model';

/** "Tue 2 Mar, 8:00 am": an instant as the branch's clock shows it. */
export function formatBranchTime(instant: string, timeZone: string): string {
  const parts = new Intl.DateTimeFormat('en-NZ', {
    timeZone,
    weekday: 'short',
    day: 'numeric',
    month: 'short',
    hour: 'numeric',
    minute: '2-digit',
    hour12: true,
  }).formatToParts(new Date(instant));
  const part = (type: Intl.DateTimeFormatPartTypes) =>
    parts.find((p) => p.type === type)?.value ?? '';
  return `${part('weekday')} ${part('day')} ${part('month')}, ${part('hour')}:${part('minute')} ${part('dayPeriod').toLowerCase()}`;
}

/** "Tue 2 Mar" for a calendar date. */
export function formatDate(date: string): string {
  const parts = new Intl.DateTimeFormat('en-NZ', {
    timeZone: 'UTC',
    weekday: 'short',
    day: 'numeric',
    month: 'short',
  }).formatToParts(new Date(`${date}T00:00:00Z`));
  const part = (type: Intl.DateTimeFormatPartTypes) =>
    parts.find((p) => p.type === type)?.value ?? '';
  return `${part('weekday')} ${part('day')} ${part('month')}`;
}

/** "Tue 2" for a calendar date: a column of the timeline. */
export function formatDayOfMonth(date: string): string {
  return formatDate(date).split(' ').slice(0, 2).join(' ');
}

/** "March 2027" for 2027-03. */
export function formatMonth(month: string): string {
  return new Intl.DateTimeFormat('en-NZ', {
    timeZone: 'UTC',
    month: 'long',
    year: 'numeric',
  }).format(new Date(`${month}-01T00:00:00Z`));
}

export const bookingKindLabels: Record<BookingKind, string> = {
  Hold: 'Hold',
  Order: 'Order',
  Maintenance: 'Maintenance',
  Transfer: 'Transfer',
};

/** How much of a product is free: all of it, some, or none. */
export type FreeLevel = 'all' | 'some' | 'none';

export function freeLevel(free: number, inService: number): FreeLevel {
  return free === 0 ? 'none' : free < inService ? 'some' : 'all';
}

/** A transfer's booking before its units are received: it blocks them without end. */
export function isUntilReceived(booking: Pick<TimelineBooking, 'kind' | 'blockedUntil'>): boolean {
  return booking.kind === 'Transfer' && booking.blockedUntil.startsWith('9999-');
}

/**
 * "Maintenance (Annual service): Tue 2 Mar, 8:00 am to Tue 2 Mar, 5:00 pm", or for a transfer
 * on its way, "Transfer (TRF-00012 to HAM01): from Tue 2 Mar, 9:00 am, due Wed 3 Mar, 12:00 pm,
 * until received".
 */
export function describeBooking(booking: TimelineBooking, timeZone: string): string {
  const what =
    (booking.kind === 'Maintenance' || booking.kind === 'Transfer') && booking.note
      ? `${bookingKindLabels[booking.kind]} (${booking.note})`
      : bookingKindLabels[booking.kind];
  if (isUntilReceived(booking)) {
    return `${what}: from ${formatBranchTime(booking.startAt, timeZone)}, due ${formatBranchTime(booking.endAt, timeZone)}, until received`;
  }

  const parts = [
    `${what}: ${formatBranchTime(booking.startAt, timeZone)} to ${formatBranchTime(booking.endAt, timeZone)}`,
  ];
  if (Date.parse(booking.blockedUntil) > Date.parse(booking.endAt)) {
    parts.push(`turnaround until ${formatBranchTime(booking.blockedUntil, timeZone)}`);
  }

  if (booking.expiresAt) {
    parts.push(`expires ${formatBranchTime(booking.expiresAt, timeZone)}`);
  }

  return parts.join('; ');
}

/** How far `timeZone` is ahead of UTC at an instant, in milliseconds. */
function offsetAt(instant: number, timeZone: string): number {
  const parts = new Intl.DateTimeFormat('en-US', {
    timeZone,
    hourCycle: 'h23',
    year: 'numeric',
    month: '2-digit',
    day: '2-digit',
    hour: '2-digit',
    minute: '2-digit',
    second: '2-digit',
  }).formatToParts(new Date(instant));
  const part = (type: Intl.DateTimeFormatPartTypes) =>
    Number(parts.find((p) => p.type === type)?.value ?? 0);
  const asUtc = Date.UTC(
    part('year'),
    part('month') - 1,
    part('day'),
    part('hour'),
    part('minute'),
    part('second'),
  );
  return asUtc - instant;
}

/**
 * The instant of midnight at the start of `date` at the branch. Days around a change of
 * daylight saving are 23 or 25 hours long, so the timeline places each day by its own midnight.
 */
export function localMidnight(date: string, timeZone: string): number {
  const wallClock = Date.parse(`${date}T00:00:00Z`);
  const guess = wallClock - offsetAt(wallClock, timeZone);
  return wallClock - offsetAt(guess, timeZone);
}
