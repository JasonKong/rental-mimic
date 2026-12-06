import type { QueryClient } from '@tanstack/react-query';
import { getListCustomersQueryKey } from '../../api/endpoints/customers/customers';

/** After a customer is added or changed: every customer list, whatever its filters. */
export function invalidateCustomerLists(queryClient: QueryClient): Promise<unknown> {
  return queryClient.invalidateQueries({ queryKey: getListCustomersQueryKey() });
}
