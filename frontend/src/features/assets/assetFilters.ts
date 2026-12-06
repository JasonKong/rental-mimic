import { AssetStatus, type ListAssetsParams } from '../../api/model';
import { defaultPageSize, readId, readPageSize } from '../../app/listParams';

/** The asset list's product, branch, status, search and page, as kept in the URL. */
export interface AssetFilters {
  productId?: number;
  branchId?: number;
  status?: AssetStatus;
  q: string;
  page: number;
  pageSize: number;
}

function readStatus(value: string | null): AssetStatus | undefined {
  return Object.values(AssetStatus).find((status) => status === value);
}

/** Reads the filters from the query string. Anything malformed is ignored, not an error. */
export function readAssetFilters(params: URLSearchParams): AssetFilters {
  return {
    productId: readId(params.get('productId')),
    branchId: readId(params.get('branchId')),
    status: readStatus(params.get('status')),
    q: params.get('q')?.trim() ?? '',
    page: readId(params.get('page')) ?? 1,
    pageSize: readPageSize(params.get('pageSize')),
  };
}

/** The query string for the filters, leaving out what is at its default so links stay short. */
export function writeAssetFilters(filters: AssetFilters): URLSearchParams {
  const params = new URLSearchParams();
  if (filters.productId !== undefined) {
    params.set('productId', String(filters.productId));
  }

  if (filters.branchId !== undefined) {
    params.set('branchId', String(filters.branchId));
  }

  if (filters.status !== undefined) {
    params.set('status', filters.status);
  }

  const q = filters.q.trim();
  if (q !== '') {
    params.set('q', q);
  }

  if (filters.page > 1) {
    params.set('page', String(filters.page));
  }

  if (filters.pageSize !== defaultPageSize) {
    params.set('pageSize', String(filters.pageSize));
  }

  return params;
}

/** The request for GET /api/assets, without the parameters that are not set. */
export function toAssetListParams(filters: AssetFilters): ListAssetsParams {
  return {
    ...(filters.productId !== undefined && { productId: filters.productId }),
    ...(filters.branchId !== undefined && { branchId: filters.branchId }),
    ...(filters.status !== undefined && { status: filters.status }),
    ...(filters.q.trim() !== '' && { q: filters.q.trim() }),
    page: filters.page,
    pageSize: filters.pageSize,
  };
}
