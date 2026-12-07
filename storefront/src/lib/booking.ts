import type { Money, PublicAvailabilityBand, PublicBranch } from '@/api/model';
import { dayOfWeek, formatDate, formatTime } from './format';

/** A branch-local date and time as the API takes them, such as `2027-03-02T08:00`. */
const localDateTime = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}$/;

/** What a visitor chose on a product page: kept in its address while they sign in (M13). */
export interface BookingChoice {
  branch: string;
  from: string;
  to: string;
  quantity: number;
}

/** The choice in a product page's address, such as `?branch=auckland&from=…&to=…&quantity=2`; parts that do not fit are left out. */
export function readChoice(search: string): Partial<BookingChoice> {
  const params = new URLSearchParams(search);
  const choice: Partial<BookingChoice> = {};
  const branch = params.get('branch');
  if (branch && /^[a-z0-9]+(?:-[a-z0-9]+)*$/.test(branch)) {
    choice.branch = branch;
  }

  for (const key of ['from', 'to'] as const) {
    const value = params.get(key);
    if (value && localDateTime.test(value)) {
      choice[key] = value;
    }
  }

  const quantity = Number(params.get('quantity'));
  if (Number.isInteger(quantity) && quantity >= 1 && quantity <= 20) {
    choice.quantity = quantity;
  }

  return choice;
}

/** A product page's address with the choice in it, to come back to after signing in. */
export function choicePath(path: string, choice: Partial<BookingChoice>): string {
  const params = new URLSearchParams();
  if (choice.branch) {
    params.set('branch', choice.branch);
  }

  if (choice.from && localDateTime.test(choice.from)) {
    params.set('from', choice.from);
  }

  if (choice.to && localDateTime.test(choice.to)) {
    params.set('to', choice.to);
  }

  if (choice.quantity) {
    params.set('quantity', String(choice.quantity));
  }

  const query = params.toString();
  return query ? `${path}?${query}` : path;
}

/** A date and a time from two inputs as one branch-local value, or none until both are filled in. */
export function joinLocal(date: string, time: string): string | undefined {
  const value = `${date}T${time}`;
  return localDateTime.test(value) ? value : undefined;
}

/** A branch's opening hours on a date, or that it is closed then. */
export function hoursOn(
  branch: PublicBranch,
  date: string,
): { opensAt: string; closesAt: string } | { closed: string } {
  const closure = branch.closures.find((c) => c.date === date);
  if (closure) {
    return { closed: `${branch.name} is closed on ${formatDate(date)}: ${closure.reason}.` };
  }

  const day = dayOfWeek(date);
  const hours = branch.openingHours.find((h) => h.dayOfWeek === day);
  if (!hours) {
    return { closed: `${branch.name} is closed on ${day}s.` };
  }

  return { opensAt: hours.opensAt.slice(0, 5), closesAt: hours.closesAt.slice(0, 5) };
}

/** The hours on a date as a sentence for the visitor. */
export function hoursText(branch: PublicBranch, date: string): string {
  const hours = hoursOn(branch, date);
  if ('closed' in hours) {
    return hours.closed;
  }

  return `Open ${formatTime(hours.opensAt)} to ${formatTime(hours.closesAt)} on ${dayOfWeek(date)}.`;
}

/** The public availability band (M13) in words; the count itself stays with the API. */
export function bandText(band: PublicAvailabilityBand): string {
  switch (band) {
    case 'Available':
      return 'Available for these dates.';
    case 'Few':
      return 'Only a few left for these dates.';
    default:
      return 'Not available for these dates. Try other dates, another branch or fewer.';
  }
}

interface ProblemBody {
  code?: string;
  detail?: string | null;
  product?: string;
  total?: Money;
}

/** A problem's detail, such as "Confirm your email address before you book.". */
export function problemDetail(data: unknown): string | undefined {
  return (data as ProblemBody | undefined)?.detail ?? undefined;
}

/** The product a 409 `NOT_AVAILABLE` names, by its slug. */
export function problemProduct(data: unknown): string | undefined {
  return (data as ProblemBody | undefined)?.product;
}

/** The total a 409 `PRICE_CHANGED` says the order would have now. */
export function problemTotal(data: unknown): Money | undefined {
  return (data as ProblemBody | undefined)?.total;
}

/**
 * A new `Idempotency-Key`. `crypto.randomUUID` needs a secure page (https, or localhost); a page
 * served over plain http elsewhere gets one from `getRandomValues`, which needs none.
 */
export function newIdempotencyKey(): string {
  if (typeof crypto.randomUUID === 'function') {
    return crypto.randomUUID();
  }

  return Array.from(crypto.getRandomValues(new Uint8Array(16)), (b) =>
    b.toString(16).padStart(2, '0'),
  ).join('');
}

/** Whole minutes left before an instant, rounded up; 0 once it has passed. */
export function minutesLeft(until: string, now: number): number {
  return Math.max(0, Math.ceil((Date.parse(until) - now) / 60_000));
}

/** A version from a response body as `If-Match` wants it. */
export function ifMatch(version: string): { 'If-Match': string } {
  return { 'If-Match': `"${version}"` };
}
