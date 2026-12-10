import dayjs from 'dayjs';
import { readId } from '../../app/listParams';

const dateFormat = 'YYYY-MM-DD';
const datePattern = /^\d{4}-\d{2}-\d{2}$/;

/** The most days a report covers; the API refuses more. */
export const maxReportDays = 366;

/** A report's branch and period, as kept in the URL. Dates are calendar days at the branch. */
export interface ReportFilters {
  branchId?: number;
  from: string;
  to: string;
  page: number;
}

/** Today's date in the browser, the end of a period that was not asked for. */
export function todayDate(): string {
  return dayjs().format(dateFormat);
}

function readDate(value: string | null): string | undefined {
  // dayjs rolls 2027-13-45 over into a later date, so a date is valid only if it prints back as it was read.
  return value !== null && datePattern.test(value) && dayjs(value).format(dateFormat) === value
    ? value
    : undefined;
}

/** Reads the filters from the query string; the period defaults to the last 30 days. */
export function readReportFilters(params: URLSearchParams, today = todayDate()): ReportFilters {
  return {
    branchId: readId(params.get('branchId')),
    from: readDate(params.get('from')) ?? dayjs(today).subtract(29, 'day').format(dateFormat),
    to: readDate(params.get('to')) ?? today,
    page: readId(params.get('page')) ?? 1,
  };
}

/** The query string for the filters: always the period, so a linked report keeps its days. */
export function writeReportFilters(filters: ReportFilters): URLSearchParams {
  const params = new URLSearchParams();
  if (filters.branchId !== undefined) {
    params.set('branchId', String(filters.branchId));
  }

  params.set('from', filters.from);
  params.set('to', filters.to);
  if (filters.page > 1) {
    params.set('page', String(filters.page));
  }

  return params;
}

/** Days in the period, both ends included; zero or less when it runs backwards. */
export function periodDays(filters: Pick<ReportFilters, 'from' | 'to'>): number {
  return dayjs(filters.to).diff(dayjs(filters.from), 'day') + 1;
}

/** Why the period cannot be asked for, or undefined when it can. */
export function periodProblem(filters: Pick<ReportFilters, 'from' | 'to'>): string | undefined {
  const days = periodDays(filters);
  if (days < 1) {
    return 'The period ends before it starts.';
  }

  return days > maxReportDays ? `A report covers at most ${maxReportDays} days.` : undefined;
}

/** The query for a report: the branch and the period, without the page. */
export function toReportParams(filters: ReportFilters) {
  return { branchId: filters.branchId, from: filters.from, to: filters.to };
}
