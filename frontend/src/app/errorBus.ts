import { ApiError } from './http';

type Listener = (error: unknown) => void;

const listeners = new Set<Listener>();

/** Hands an error to the app's one error handler (GlobalErrorHandler), wherever it happened. */
export function reportError(error: unknown): void {
  for (const listener of listeners) {
    listener(error);
  }
}

export function subscribeToErrors(listener: Listener): () => void {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

/** The session cookie is missing or expired: the user has to sign in again. */
export function isSessionEnded(error: unknown): boolean {
  return error instanceof ApiError && error.status === 401 && error.code === 'UNAUTHENTICATED';
}
