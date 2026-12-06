import { MutationCache, QueryCache, QueryClient } from '@tanstack/react-query';
import { isSessionEnded, reportError } from './errorBus';
import { ApiError } from './http';

/** Per-query and per-mutation flags for the error handling below. */
export interface AppMeta extends Record<string, unknown> {
  /** The component shows this error itself (a form, or a page that renders 403/404). */
  handlesErrors?: boolean;
  /** The session check in RequireSession, which redirects to sign-in on its own. */
  sessionCheck?: boolean;
}

declare module '@tanstack/react-query' {
  interface Register {
    queryMeta: AppMeta;
    mutationMeta: AppMeta;
  }
}

/**
 * Every failed query or mutation goes to the one error handler unless its component handles
 * the error itself. An ended session always goes there, so the user is sent to sign in.
 */
function route(error: unknown, meta: AppMeta | undefined): void {
  if (meta?.sessionCheck) {
    return;
  }

  if (isSessionEnded(error) || !meta?.handlesErrors) {
    reportError(error);
  }
}

export function createQueryClient(): QueryClient {
  return new QueryClient({
    queryCache: new QueryCache({ onError: (error, query) => route(error, query.meta) }),
    mutationCache: new MutationCache({
      onError: (error, _variables, _context, mutation) => route(error, mutation.meta),
    }),
    defaultOptions: {
      queries: {
        staleTime: 30_000,
        refetchOnWindowFocus: false,
        // An answer from the API is final; only a failed connection is worth another try.
        retry: (failureCount, error) => !(error instanceof ApiError) && failureCount < 2,
      },
    },
  });
}
