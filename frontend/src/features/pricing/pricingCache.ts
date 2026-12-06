import type { QueryClient } from '@tanstack/react-query';
import { getListPriceListsQueryKey } from '../../api/endpoints/pricing/pricing';

/** After a list is copied or its rates saved: the list of price lists, with its rate counts. */
export function invalidatePriceLists(queryClient: QueryClient): Promise<unknown> {
  return queryClient.invalidateQueries({ queryKey: getListPriceListsQueryKey() });
}
