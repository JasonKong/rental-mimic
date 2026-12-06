import type { QueryClient } from '@tanstack/react-query';

/** Every availability answer (counts, search, calendar, timeline) after a booking changes. */
export function invalidateAvailability(queryClient: QueryClient): Promise<void> {
  return queryClient.invalidateQueries({
    predicate: (query) =>
      typeof query.queryKey[0] === 'string' && query.queryKey[0].startsWith('/api/availability'),
  });
}
