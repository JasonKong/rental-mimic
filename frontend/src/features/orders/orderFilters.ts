import { OrderSource, OrderStatus, type ListOrdersParams } from '../../api/model';
import { defaultPageSize, readId, readPageSize } from '../../app/listParams';
import { readDate } from '../availability/availabilityParams';

/**
 * The order list's search, branch, status, source (M13), customer, pickup dates and page, as kept
 * in the URL. The dates are branch-local pickup dates, yyyy-MM-dd.
 */
export interface OrderFilters {
  q: string;
  branchId?: number;
  status?: OrderStatus;
  source?: OrderSource;
  customerId?: number;
  from?: string;
  to?: string;
  page: number;
  pageSize: number;
}

function readStatus(value: string | null): OrderStatus | undefined {
  return Object.values(OrderStatus).find((status) => status === value);
}

function readSource(value: string | null): OrderSource | undefined {
  return Object.values(OrderSource).find((source) => source === value);
}

/** Reads the filters from the query string. Anything malformed is ignored, not an error. */
export function readOrderFilters(params: URLSearchParams): OrderFilters {
  return {
    q: params.get('q')?.trim() ?? '',
    branchId: readId(params.get('branchId')),
    status: readStatus(params.get('status')),
    source: readSource(params.get('source')),
    customerId: readId(params.get('customerId')),
    from: readDate(params.get('from')),
    to: readDate(params.get('to')),
    page: readId(params.get('page')) ?? 1,
    pageSize: readPageSize(params.get('pageSize')),
  };
}

/** The query string for the filters, leaving out what is at its default so links stay short. */
export function writeOrderFilters(filters: OrderFilters): URLSearchParams {
  const params = new URLSearchParams();
  const q = filters.q.trim();
  if (q !== '') {
    params.set('q', q);
  }

  for (const key of ['branchId', 'status', 'source', 'customerId', 'from', 'to'] as const) {
    const value = filters[key];
    if (value !== undefined) {
      params.set(key, String(value));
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

/** The request for GET /api/orders, without the parameters that are not set. */
export function toOrderListParams(filters: OrderFilters): ListOrdersParams {
  return {
    ...(filters.q.trim() !== '' && { q: filters.q.trim() }),
    ...(filters.branchId !== undefined && { branchId: filters.branchId }),
    ...(filters.status !== undefined && { status: filters.status }),
    ...(filters.source !== undefined && { source: filters.source }),
    ...(filters.customerId !== undefined && { customerId: filters.customerId }),
    ...(filters.from !== undefined && { from: filters.from }),
    ...(filters.to !== undefined && { to: filters.to }),
    page: filters.page,
    pageSize: filters.pageSize,
  };
}
