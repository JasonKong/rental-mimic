import type { QueryClient } from '@tanstack/react-query';

const prefixes = ['/api/assets', '/api/products', '/api/availability', '/api/orders'];

/**
 * After a repair is opened, changed or closed: repair lists, the unit and its history, stock,
 * availability, the service due list and the branch board, which all depend on the unit's status.
 */
export function refreshAfterRepair(queryClient: QueryClient): Promise<void> {
  return queryClient.invalidateQueries({
    predicate: ({ queryKey }) => {
      const key = queryKey[0];
      return (
        typeof key === 'string' &&
        (prefixes.some((prefix) => key.startsWith(prefix)) ||
          /^\/api\/branches\/\d+\/(repairs|service-due|board)/.test(key) ||
          key.startsWith('/api/repairs'))
      );
    },
  });
}
