import { CustomerType, type ListCustomersParams } from '../../api/model';
import { defaultPageSize, readBoolean, readId, readPageSize } from '../../app/listParams';

export const customerSorts = ['name', '-name', 'code', '-code'] as const;

/** How the API sorts customers: by name or code, a leading minus for descending. */
export type CustomerSort = (typeof customerSorts)[number];

type SortColumn = 'name' | 'code';

/** The customer list's search, filters, sort and page, as kept in the URL. */
export interface CustomerFilters {
  q: string;
  type?: CustomerType;
  active?: boolean;
  /** Undefined means the API's default, by name. */
  sort?: CustomerSort;
  page: number;
  pageSize: number;
}

function readType(value: string | null): CustomerType | undefined {
  return Object.values(CustomerType).find((type) => type === value);
}

function readSort(value: string | null): CustomerSort | undefined {
  return customerSorts.find((sort) => sort === value && sort !== 'name');
}

/** Reads the filters from the query string. Anything malformed is ignored, not an error. */
export function readCustomerFilters(params: URLSearchParams): CustomerFilters {
  return {
    q: params.get('q')?.trim() ?? '',
    type: readType(params.get('type')),
    active: readBoolean(params.get('active')),
    sort: readSort(params.get('sort')),
    page: readId(params.get('page')) ?? 1,
    pageSize: readPageSize(params.get('pageSize')),
  };
}

/** The query string for the filters, leaving out what is at its default so links stay short. */
export function writeCustomerFilters(filters: CustomerFilters): URLSearchParams {
  const params = new URLSearchParams();
  const q = filters.q.trim();
  if (q !== '') {
    params.set('q', q);
  }

  if (filters.type !== undefined) {
    params.set('type', filters.type);
  }

  if (filters.active !== undefined) {
    params.set('active', String(filters.active));
  }

  if (filters.sort !== undefined && filters.sort !== 'name') {
    params.set('sort', filters.sort);
  }

  if (filters.page > 1) {
    params.set('page', String(filters.page));
  }

  if (filters.pageSize !== defaultPageSize) {
    params.set('pageSize', String(filters.pageSize));
  }

  return params;
}

/** The request for GET /api/customers, without the parameters that are not set. */
export function toCustomerListParams(filters: CustomerFilters): ListCustomersParams {
  return {
    ...(filters.q.trim() !== '' && { q: filters.q.trim() }),
    ...(filters.type !== undefined && { type: filters.type }),
    ...(filters.active !== undefined && { active: filters.active }),
    ...(filters.sort !== undefined && { sort: filters.sort }),
    page: filters.page,
    pageSize: filters.pageSize,
  };
}

/** The table's sort indicator for a column, from the filters' sort. */
export function customerSortOrderOf(
  sort: CustomerSort | undefined,
  column: SortColumn,
): 'ascend' | 'descend' | null {
  const current = sort ?? 'name';
  return current === column ? 'ascend' : current === `-${column}` ? 'descend' : null;
}

/** The filters' sort for a click on a column's sorter; no order means the default. */
export function customerSortFrom(
  column: string,
  order: 'ascend' | 'descend' | null | undefined,
): CustomerSort | undefined {
  if (order === null || order === undefined || (column !== 'name' && column !== 'code')) {
    return undefined;
  }

  const sort: CustomerSort = order === 'ascend' ? column : `-${column}`;
  return sort === 'name' ? undefined : sort;
}
