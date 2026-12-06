import type { QueryClient } from '@tanstack/react-query';
import {
  getGetBranchCalendarQueryKey,
  getListBranchesQueryKey,
  getListClosuresQueryKey,
} from '../../api/endpoints/branches/branches';
import { getListRegionsQueryKey } from '../../api/endpoints/regions/regions';

/** After a branch is created or changed: the branch list, and the regions' branch counts. */
export function invalidateBranchLists(queryClient: QueryClient): Promise<unknown> {
  return Promise.all([
    queryClient.invalidateQueries({ queryKey: getListBranchesQueryKey() }),
    queryClient.invalidateQueries({ queryKey: getListRegionsQueryKey() }),
  ]);
}

/** After a branch's closures change: its closure list and calendar, whatever their range. */
export function invalidateClosures(queryClient: QueryClient, branchId: number): Promise<unknown> {
  return Promise.all([
    queryClient.invalidateQueries({ queryKey: getListClosuresQueryKey(branchId) }),
    queryClient.invalidateQueries({ queryKey: getGetBranchCalendarQueryKey(branchId) }),
  ]);
}
