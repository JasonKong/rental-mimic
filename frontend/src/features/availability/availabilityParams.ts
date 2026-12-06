import type {
  GetAvailabilityCalendarParams,
  GetAvailabilityTimelineParams,
  SearchAvailabilityParams,
} from '../../api/model';
import { defaultPageSize, readId, readPageSize } from '../../app/listParams';

const localMinute = /^\d{4}-(0[1-9]|1[0-2])-(0[1-9]|[12]\d|3[01])T([01]\d|2[0-3]):[0-5]\d$/;
const calendarDate = /^\d{4}-(0[1-9]|1[0-2])-(0[1-9]|[12]\d|3[01])$/;
const calendarMonth = /^\d{4}-(0[1-9]|1[0-2])$/;

/** Whether a date such as 2027-02-30 is on the calendar. */
function exists(date: string): boolean {
  return new Date(`${date}T00:00:00Z`).toISOString().startsWith(date);
}

/** A branch-local date-time in whole minutes, as the API takes it: 2027-03-02T08:00. */
export function readLocalMinute(value: string | null): string | undefined {
  return value !== null && localMinute.test(value) && exists(value.slice(0, 10))
    ? value
    : undefined;
}

export function readDate(value: string | null): string | undefined {
  return value !== null && calendarDate.test(value) && exists(value) ? value : undefined;
}

export function readMonth(value: string | null): string | undefined {
  return value !== null && calendarMonth.test(value) ? value : undefined;
}

/** 2027-03-30 plus 3 days is 2027-04-02. Calendar arithmetic, with no time zone involved. */
export function addDays(date: string, days: number): string {
  const day = new Date(`${date}T00:00:00Z`);
  day.setUTCDate(day.getUTCDate() + days);
  return day.toISOString().slice(0, 10);
}

/** 2027-12 plus 1 month is 2028-01. */
export function addMonths(month: string, months: number): string {
  const first = new Date(`${month}-01T00:00:00Z`);
  first.setUTCMonth(first.getUTCMonth() + months);
  return first.toISOString().slice(0, 7);
}

/** Today's date on the branch's wall calendar. */
export function todayAt(timeZone: string, now = new Date()): string {
  return new Intl.DateTimeFormat('en-CA', {
    timeZone,
    year: 'numeric',
    month: '2-digit',
    day: '2-digit',
  }).format(now);
}

/** The weeks of a month, Monday first, with null before the first and after the last day. */
export function monthWeeks(month: string): (string | null)[][] {
  const first = `${month}-01`;
  const lead = (new Date(`${first}T00:00:00Z`).getUTCDay() + 6) % 7;
  const days: (string | null)[] = Array.from({ length: lead }, () => null);
  for (let date = first; date.startsWith(month); date = addDays(date, 1)) {
    days.push(date);
  }

  while (days.length % 7 !== 0) {
    days.push(null);
  }

  return Array.from({ length: days.length / 7 }, (_, week) => days.slice(week * 7, week * 7 + 7));
}

/** The availability search as the URL keeps it. */
export interface AvailabilitySearch {
  branchId?: number;
  from?: string;
  to?: string;
  categoryId?: number;
  q: string;
  page: number;
  pageSize: number;
}

export function readAvailabilitySearch(params: URLSearchParams): AvailabilitySearch {
  return {
    branchId: readId(params.get('branchId')),
    from: readLocalMinute(params.get('from')),
    to: readLocalMinute(params.get('to')),
    categoryId: readId(params.get('categoryId')),
    q: params.get('q')?.trim() ?? '',
    page: readId(params.get('page')) ?? 1,
    pageSize: readPageSize(params.get('pageSize')),
  };
}

export function writeAvailabilitySearch(search: AvailabilitySearch): URLSearchParams {
  const params = new URLSearchParams();
  const set = (key: string, value: string | number | undefined) => {
    if (value !== undefined && value !== '') {
      params.set(key, String(value));
    }
  };
  set('branchId', search.branchId);
  set('from', search.from);
  set('to', search.to);
  set('categoryId', search.categoryId);
  set('q', search.q.trim());
  set('page', search.page > 1 ? search.page : undefined);
  set('pageSize', search.pageSize !== defaultPageSize ? search.pageSize : undefined);
  return params;
}

/** The request for GET /api/availability/search, or undefined until a branch and a period are chosen. */
export function toSearchParams(search: AvailabilitySearch): SearchAvailabilityParams | undefined {
  const { branchId, from, to } = search;
  if (branchId === undefined || from === undefined || to === undefined) {
    return undefined;
  }

  return {
    branchId,
    from,
    to,
    ...(search.categoryId !== undefined && { categoryId: search.categoryId }),
    ...(search.q.trim() !== '' && { q: search.q.trim() }),
    page: search.page,
    pageSize: search.pageSize,
  };
}

/** One product at one branch, as the calendar and the timeline keep it in the URL. */
export interface ProductView {
  branchId?: number;
  productId?: number;
}

export interface CalendarView extends ProductView {
  month?: string;
}

export function readCalendarView(params: URLSearchParams): CalendarView {
  return {
    branchId: readId(params.get('branchId')),
    productId: readId(params.get('productId')),
    month: readMonth(params.get('month')),
  };
}

export function writeCalendarView(view: CalendarView): URLSearchParams {
  return withoutEmpty({ branchId: view.branchId, productId: view.productId, month: view.month });
}

export function toCalendarParams(
  view: CalendarView,
  month: string,
): GetAvailabilityCalendarParams | undefined {
  return view.branchId === undefined || view.productId === undefined
    ? undefined
    : { branchId: view.branchId, productId: view.productId, month };
}

export const timelineSpans = [7, 14] as const;
export type TimelineSpan = (typeof timelineSpans)[number];

export interface TimelineView extends ProductView {
  start?: string;
  days: TimelineSpan;
}

export function readTimelineView(params: URLSearchParams): TimelineView {
  return {
    branchId: readId(params.get('branchId')),
    productId: readId(params.get('productId')),
    start: readDate(params.get('start')),
    days: params.get('days') === '14' ? 14 : 7,
  };
}

export function writeTimelineView(view: TimelineView): URLSearchParams {
  return withoutEmpty({
    branchId: view.branchId,
    productId: view.productId,
    start: view.start,
    days: view.days === 7 ? undefined : view.days,
  });
}

/** From midnight at the start of the first day to midnight after the last, at the branch. */
export function toTimelineParams(
  view: TimelineView,
  start: string,
): GetAvailabilityTimelineParams | undefined {
  return view.branchId === undefined || view.productId === undefined
    ? undefined
    : {
        branchId: view.branchId,
        productId: view.productId,
        from: `${start}T00:00`,
        to: `${addDays(start, view.days)}T00:00`,
      };
}

function withoutEmpty(values: Record<string, string | number | undefined>): URLSearchParams {
  const params = new URLSearchParams();
  for (const [key, value] of Object.entries(values)) {
    if (value !== undefined) {
      params.set(key, String(value));
    }
  }

  return params;
}
