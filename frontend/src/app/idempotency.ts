import { useMemo, useRef } from 'react';
import { ApiError } from './http';

export interface IdempotencyKeys {
  /** The key for this request: the same one while the request is the same, a new one when it changes. */
  keyFor(request: unknown): string;
  /**
   * After an attempt. An answer from the API ends the key, since the API keeps it with that answer
   * for 24 hours; a request that never reached it, or a server error, keeps it for the retry.
   */
  settle(error?: unknown): void;
}

/**
 * Idempotency keys for a form or a button. Pass everything that makes the request what it is,
 * the version sent in If-Match included: the API compares the method, path and body of a repeat,
 * not its headers.
 */
export function useIdempotencyKeys(): IdempotencyKeys {
  const last = useRef<{ request: string; key: string } | null>(null);
  return useMemo(
    () => ({
      keyFor(request: unknown) {
        const text = JSON.stringify(request);
        if (last.current?.request !== text) {
          last.current = { request: text, key: crypto.randomUUID() };
        }

        return last.current.key;
      },
      settle(error?: unknown) {
        const reachedApi = error === undefined || (error instanceof ApiError && error.status < 500);
        if (reachedApi) {
          last.current = null;
        }
      },
    }),
    [],
  );
}
