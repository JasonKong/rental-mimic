import type { ListProductsParams } from '../../api/model';
import { defaultPageSize, readBoolean, readId, readPageSize } from '../../app/listParams';

export const productSorts = ['name', '-name', 'sku', '-sku'] as const;

/** How the API sorts products: by name or SKU, a leading minus for descending. */
export type ProductSort = (typeof productSorts)[number];

/** The catalogue browser's category, search, filters, sort and page, as kept in the URL. */
export interface ProductFilters {
  categoryId?: number;
  q: string;
  active?: boolean;
  /** Undefined means the API's default, by name. */
  sort?: ProductSort;
  page: number;
  pageSize: number;
}

function readSort(value: string | null): ProductSort | undefined {
  return productSorts.find((sort) => sort === value && sort !== 'name');
}

/** Reads the filters from the query string. Anything malformed is ignored, not an error. */
export function readProductFilters(params: URLSearchParams): ProductFilters {
  return {
    categoryId: readId(params.get('categoryId')),
    q: params.get('q')?.trim() ?? '',
    active: readBoolean(params.get('active')),
    sort: readSort(params.get('sort')),
    page: readId(params.get('page')) ?? 1,
    pageSize: readPageSize(params.get('pageSize')),
  };
}

/** The query string for the filters, leaving out what is at its default so links stay short. */
export function writeProductFilters(filters: ProductFilters): URLSearchParams {
  const params = new URLSearchParams();
  if (filters.categoryId !== undefined) {
    params.set('categoryId', String(filters.categoryId));
  }

  const q = filters.q.trim();
  if (q !== '') {
    params.set('q', q);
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

/** The request for GET /api/products, without the parameters that are not set. */
export function toProductListParams(filters: ProductFilters): ListProductsParams {
  return {
    ...(filters.categoryId !== undefined && { categoryId: filters.categoryId }),
    ...(filters.q.trim() !== '' && { q: filters.q.trim() }),
    ...(filters.active !== undefined && { active: filters.active }),
    ...(filters.sort !== undefined && { sort: filters.sort }),
    page: filters.page,
    pageSize: filters.pageSize,
  };
}

/** The table's sort indicator for a column, from the filters' sort. */
export function sortOrderOf(
  sort: ProductSort | undefined,
  column: 'name' | 'sku',
): 'ascend' | 'descend' | null {
  const current = sort ?? 'name';
  return current === column ? 'ascend' : current === `-${column}` ? 'descend' : null;
}

/** The filters' sort for a click on a column's sorter; no order means the default. */
export function sortFrom(column: string, order: 'ascend' | 'descend' | null | undefined) {
  if (order === null || order === undefined || (column !== 'name' && column !== 'sku')) {
    return undefined;
  }

  const sort: ProductSort = order === 'ascend' ? column : `-${column}`;
  return sort === 'name' ? undefined : sort;
}
