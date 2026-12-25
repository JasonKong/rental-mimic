import type { OrderEventData, OrderEventType, OrderSummary } from '../../api/model';
import { formatMoney } from '../quotes/quoteFormat';

const atOffset = /^(\d{4}-\d{2}-\d{2}T\d{2}:\d{2})(?::\d{2}(?:\.\d+)?)?(?:Z|[+-]\d{2}:\d{2})$/;

const wallClock = new Intl.DateTimeFormat('en-NZ', {
  timeZone: 'UTC',
  weekday: 'short',
  day: 'numeric',
  month: 'short',
  year: 'numeric',
  hour: 'numeric',
  minute: '2-digit',
  hour12: true,
});

/** The parts of an order's time as the clock on the branch's wall showed it. */
function wallClockParts(instant: string) {
  const match = atOffset.exec(instant);
  const parts = wallClock.formatToParts(new Date(match ? `${match[1]}:00Z` : instant));
  return (type: Intl.DateTimeFormatPartTypes) => parts.find((p) => p.type === type)?.value ?? '';
}

/**
 * "Tue 2 Mar 2027, 8:00 am": an order's time as the clock on the branch's wall showed it. The
 * API sends an order's times at the branch's offset, so the time is read as it was sent, wherever
 * the browser is.
 */
export function formatOrderTime(instant: string): string {
  const part = wallClockParts(instant);
  return `${part('weekday')} ${part('day')} ${part('month')} ${part('year')}, ${formatOrderClock(instant)}`;
}

/** "8:00 am": the time of day of an order's time, on the branch's clock. */
export function formatOrderClock(instant: string): string {
  const part = wallClockParts(instant);
  return `${part('hour')}:${part('minute')} ${part('dayPeriod').toLowerCase()}`;
}

/** An order still on rent after its return time, as the board counts it. */
export function isOverdue(
  order: Pick<OrderSummary, 'status' | 'returnAt'>,
  now = new Date(),
): boolean {
  return order.status === 'OnRent' && new Date(order.returnAt) < now;
}

/** "7:30 am" for a time of day the API sends as 07:30:00. */
export function formatClock(time: string): string {
  const [hours = 0, minutes = 0] = time.split(':').map(Number);
  const hour = hours % 12 === 0 ? 12 : hours % 12;
  return `${hour}:${String(minutes).padStart(2, '0')} ${hours < 12 ? 'am' : 'pm'}`;
}

export const orderEventLabels: Record<OrderEventType, string> = {
  Created: 'Created as a quote',
  Edited: 'Edited',
  Confirmed: 'Confirmed',
  CheckedOut: 'Checked out',
  CheckedIn: 'Checked in',
  Closed: 'Closed',
  Cancelled: 'Cancelled',
  DepositPaid: 'Deposit paid',
  DepositRefunded: 'Deposit refunded',
  ChargeAdded: 'Charge added',
  CreditNoteIssued: 'Credit note issued',
  DebitNoteIssued: 'Debit note issued',
  CreditNoteReversed: 'Credit note taken back',
  ChargeRemoved: 'Charge removed',
  PaymentTaken: 'Payment taken',
  RefundGiven: 'Refund given',
  WrittenOff: 'Written off',
};

export const orderEventColors: Record<OrderEventType, string> = {
  Created: 'blue',
  Edited: 'gray',
  Confirmed: 'blue',
  CheckedOut: 'green',
  CheckedIn: 'green',
  Closed: 'gray',
  Cancelled: 'red',
  DepositPaid: 'green',
  DepositRefunded: 'gray',
  ChargeAdded: 'orange',
  CreditNoteIssued: 'purple',
  DebitNoteIssued: 'orange',
  CreditNoteReversed: 'orange',
  ChargeRemoved: 'gray',
  PaymentTaken: 'green',
  RefundGiven: 'gray',
  WrittenOff: 'red',
};

/** What an event recorded, a line each: the new total, the units, swaps, damage, a deposit or a reason. */
export function describeEventData(data: OrderEventData | null): string[] {
  if (data === null) {
    return [];
  }

  const lines: string[] = [];
  if (data.total) {
    lines.push(`Total ${formatMoney(data.total)}`);
  }

  if (data.units && data.units.length > 0) {
    lines.push(`Units ${data.units.join(', ')}`);
  }

  for (const swap of data.swaps ?? []) {
    lines.push(`${swap.to} went out instead of ${swap.from}`);
  }

  if (data.damaged && data.damaged.length > 0) {
    lines.push(`Damaged ${data.damaged.join(', ')}`);
  }

  if (data.deposit) {
    lines.push(`Deposit ${formatMoney(data.deposit)}`);
  }

  if (data.amount) {
    lines.push(`Amount ${formatMoney(data.amount)}`);
  }

  if (data.detail) {
    lines.push(data.detail);
  }

  if (data.reason) {
    lines.push(`Reason: ${data.reason}`);
  }

  return lines;
}
