import { UserRole, type ListUsersParams } from '../../api/model';
import { defaultPageSize, readBoolean, readId, readPageSize } from '../../app/listParams';

/** The user list's search, filters and page, as kept in the URL. */
export interface UserFilters {
  q: string;
  role?: UserRole;
  active?: boolean;
  page: number;
  pageSize: number;
}

/** Reads the filters from the query string. Anything malformed is ignored, not an error. */
export function readUserFilters(params: URLSearchParams): UserFilters {
  const role = params.get('role');
  return {
    q: params.get('q')?.trim() ?? '',
    role: Object.values(UserRole).find((r) => r === role),
    active: readBoolean(params.get('active')),
    page: readId(params.get('page')) ?? 1,
    pageSize: readPageSize(params.get('pageSize')),
  };
}

/** The query string for the filters, leaving out what is at its default. */
export function writeUserFilters(filters: UserFilters): URLSearchParams {
  const params = new URLSearchParams();
  if (filters.q.trim() !== '') {
    params.set('q', filters.q.trim());
  }

  if (filters.role !== undefined) {
    params.set('role', filters.role);
  }

  if (filters.active !== undefined) {
    params.set('active', String(filters.active));
  }

  if (filters.page > 1) {
    params.set('page', String(filters.page));
  }

  if (filters.pageSize !== defaultPageSize) {
    params.set('pageSize', String(filters.pageSize));
  }

  return params;
}

/** The request for GET /api/users, without the parameters that are not set. */
export function toUserListParams(filters: UserFilters): ListUsersParams {
  return {
    ...(filters.q.trim() !== '' && { q: filters.q.trim() }),
    ...(filters.role !== undefined && { role: filters.role }),
    ...(filters.active !== undefined && { active: filters.active }),
    page: filters.page,
    pageSize: filters.pageSize,
  };
}
