import type { QueryClient } from '@tanstack/react-query';
import { getGetBranchBoardQueryKey } from '../../api/endpoints/orders/orders';
import {
  getGetTransferQueryKey,
  getListTransfersQueryKey,
} from '../../api/endpoints/transfers/transfers';
import type { TransferResponse } from '../../api/model';
import { invalidateAvailability } from '../availability/availabilityCache';

const startsWith = (prefix: string) => ({
  predicate: (query: { queryKey: readonly unknown[] }) =>
    typeof query.queryKey[0] === 'string' && query.queryKey[0].startsWith(prefix),
});

/**
 * After a transfer is requested or moves on: the transfer itself, transfer lists and candidates,
 * both branches' boards, availability, and assets, since a receipt moves them to another branch.
 */
export function refreshTransfer(
  queryClient: QueryClient,
  transfer: TransferResponse,
): Promise<unknown> {
  queryClient.setQueryData(getGetTransferQueryKey(transfer.id), transfer);
  return Promise.all([
    queryClient.invalidateQueries({ queryKey: getListTransfersQueryKey() }),
    queryClient.invalidateQueries(startsWith('/api/transfers/candidates')),
    queryClient.invalidateQueries({ queryKey: getGetBranchBoardQueryKey(transfer.from.id) }),
    queryClient.invalidateQueries({ queryKey: getGetBranchBoardQueryKey(transfer.to.id) }),
    queryClient.invalidateQueries(startsWith('/api/assets')),
    invalidateAvailability(queryClient),
  ]);
}
