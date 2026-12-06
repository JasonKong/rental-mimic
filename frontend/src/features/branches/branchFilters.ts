import type { ListBranchesParams } from '../../api/model';

/** The branch list's search, filters and page, as kept in the URL. */
export interface BranchFilters {
  q: string;
  regionId?: number;
  active?: boolean;
  page: number;
  pageSize: number;
}

export const defaultPageSize = 20;
export const pageSizes = [10, 20, 50, 100];

const positiveInteger = /^[1-9][0-9]{0,8}$/;

function readId(value: string | null): number | undefined {
  return value !== null && positiveInteger.test(value) ? Number(value) : undefined;
}

/** Reads the filters from the query string. Anything malformed is ignored, not an error. */
export function readBranchFilters(params: URLSearchParams): BranchFilters {
  const active = params.get('active');
  const pageSize = readId(params.get('pageSize'));
  return {
    q: params.get('q')?.trim() ?? '',
    regionId: readId(params.get('regionId')),
    active: active === 'true' ? true : active === 'false' ? false : undefined,
    page: readId(params.get('page')) ?? 1,
    pageSize: pageSize !== undefined && pageSizes.includes(pageSize) ? pageSize : defaultPageSize,
  };
}

/** The query string for the filters, leaving out what is at its default so links stay short. */
export function writeBranchFilters(filters: BranchFilters): URLSearchParams {
  const params = new URLSearchParams();
  const q = filters.q.trim();
  if (q !== '') {
    params.set('q', q);
  }

  if (filters.regionId !== undefined) {
    params.set('regionId', String(filters.regionId));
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

/** The request for GET /api/branches, without the parameters that are not set. */
export function toListParams(filters: BranchFilters): ListBranchesParams {
  return {
    ...(filters.q.trim() !== '' && { q: filters.q.trim() }),
    ...(filters.regionId !== undefined && { regionId: filters.regionId }),
    ...(filters.active !== undefined && { active: filters.active }),
    page: filters.page,
    pageSize: filters.pageSize,
  };
}
