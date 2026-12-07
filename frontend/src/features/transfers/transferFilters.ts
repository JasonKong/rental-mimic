import { TransferDirection, TransferStatus, type ListTransfersParams } from '../../api/model';
import { defaultPageSize, readId, readPageSize } from '../../app/listParams';

/** The transfer list's branch, direction, status and page, as kept in the URL. */
export interface TransferFilters {
  branchId?: number;
  /** Only with a branch: those leaving it or those coming to it. */
  direction?: NonNullable<TransferDirection>;
  status?: TransferStatus;
  page: number;
  pageSize: number;
}

function readEnum<T extends string>(
  values: Record<string, T>,
  value: string | null,
): T | undefined {
  return Object.values(values).find((item) => item === value);
}

/** Reads the filters from the query string. Anything malformed is ignored, not an error. */
export function readTransferFilters(params: URLSearchParams): TransferFilters {
  const branchId = readId(params.get('branchId'));
  return {
    branchId,
    direction:
      branchId === undefined ? undefined : readEnum(TransferDirection, params.get('direction')),
    status: readEnum(TransferStatus, params.get('status')),
    page: readId(params.get('page')) ?? 1,
    pageSize: readPageSize(params.get('pageSize')),
  };
}

/** The query string for the filters, leaving out what is at its default so links stay short. */
export function writeTransferFilters(filters: TransferFilters): URLSearchParams {
  const params = new URLSearchParams();
  if (filters.branchId !== undefined) {
    params.set('branchId', String(filters.branchId));
    if (filters.direction !== undefined) {
      params.set('direction', filters.direction);
    }
  }

  if (filters.status !== undefined) {
    params.set('status', filters.status);
  }

  if (filters.page > 1) {
    params.set('page', String(filters.page));
  }

  if (filters.pageSize !== defaultPageSize) {
    params.set('pageSize', String(filters.pageSize));
  }

  return params;
}

/** The request for GET /api/transfers, without the parameters that are not set. */
export function toTransferListParams(filters: TransferFilters): ListTransfersParams {
  return {
    ...(filters.branchId !== undefined && { branchId: filters.branchId }),
    ...(filters.branchId !== undefined &&
      filters.direction !== undefined && { direction: filters.direction }),
    ...(filters.status !== undefined && { status: filters.status }),
    page: filters.page,
    pageSize: filters.pageSize,
  };
}
