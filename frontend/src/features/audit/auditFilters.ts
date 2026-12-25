import { AuditKind, type ListAuditEntriesParams } from '../../api/model';
import { defaultPageSize, readId, readPageSize } from '../../app/listParams';
import { addDays, readDate } from '../availability/availabilityParams';

/** The audit log's filters and page, as kept in the URL. The dates are the browser's days. */
export interface AuditFilters {
  userId?: number;
  kind?: AuditKind;
  /** The first day, as yyyy-mm-dd. */
  from?: string;
  /** The last day, as yyyy-mm-dd, included. */
  to?: string;
  page: number;
  pageSize: number;
}

export const auditKindLabels: Record<AuditKind, string> = {
  UserCreated: 'User created',
  UserChanged: 'User changed',
  UserDisabled: 'User disabled',
  UserEnabled: 'User enabled',
  PasswordSet: 'Password set by an admin',
  PasswordChanged: 'Own password changed',
  TwoFactorEnabled: 'Two-factor turned on',
  TwoFactorDisabled: 'Two-factor turned off',
  TwoFactorReset: 'Two-factor turned off by an admin',
  RecoveryCodesRenewed: 'New recovery codes',
  SignedIn: 'Signed in',
  SignInFailed: 'Sign-in failed',
  SignedOut: 'Signed out',
  CustomerRegistered: 'Customer registered online',
  CustomerEmailConfirmed: 'Customer email confirmed',
  CustomerPasswordReset: 'Customer password reset',
  CustomerClosed: 'Customer closed their account',
  CustomerLocked: 'Customer login locked',
  CustomerUnlocked: 'Customer login unlocked',
  UnconfirmedLoginDeleted: 'Unconfirmed login deleted',
};

export const auditKindOptions = Object.values(AuditKind).map((kind) => ({
  value: kind,
  label: auditKindLabels[kind],
}));

/** Reads the filters from the query string. Anything malformed is ignored, not an error. */
export function readAuditFilters(params: URLSearchParams): AuditFilters {
  const kind = params.get('kind');
  return {
    userId: readId(params.get('userId')),
    kind: Object.values(AuditKind).find((k) => k === kind),
    from: readDate(params.get('from')),
    to: readDate(params.get('to')),
    page: readId(params.get('page')) ?? 1,
    pageSize: readPageSize(params.get('pageSize')),
  };
}

/** The query string for the filters, leaving out what is at its default. */
export function writeAuditFilters(filters: AuditFilters): URLSearchParams {
  const params = new URLSearchParams();
  if (filters.userId !== undefined) {
    params.set('userId', String(filters.userId));
  }

  for (const key of ['kind', 'from', 'to'] as const) {
    const value = filters[key];
    if (value !== undefined) {
      params.set(key, value);
    }
  }

  if (filters.page > 1) {
    params.set('page', String(filters.page));
  }

  if (filters.pageSize !== defaultPageSize) {
    params.set('pageSize', String(filters.pageSize));
  }

  return params;
}

/** The start of a day on the browser's clock, as an instant. */
function startOfDay(date: string): string {
  return new Date(`${date}T00:00:00`).toISOString();
}

/**
 * The request for GET /api/audit. The API takes instants; the days are the browser's, from the
 * start of the first to the start of the day after the last.
 */
export function toAuditListParams(filters: AuditFilters): ListAuditEntriesParams {
  return {
    ...(filters.userId !== undefined && { userId: filters.userId }),
    ...(filters.kind !== undefined && { kind: filters.kind }),
    ...(filters.from !== undefined && { from: startOfDay(filters.from) }),
    ...(filters.to !== undefined && { to: startOfDay(addDays(filters.to, 1)) }),
    page: filters.page,
    pageSize: filters.pageSize,
  };
}
