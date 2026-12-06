import { http, HttpResponse } from 'msw';
import { setupServer } from 'msw/node';
import type { MeResponse } from '../api/model';

/** The API, as the tests see it. Each test adds the handlers it needs with `server.use`. */
export const server = setupServer();

export function problem(
  status: number,
  code: string,
  title: string,
  errors?: Record<string, string[]>,
  detail?: string,
) {
  return HttpResponse.json(
    { status, code, title, ...(errors ? { errors } : {}), ...(detail ? { detail } : {}) },
    { status, headers: { 'Content-Type': 'application/problem+json' } },
  );
}

/** GET /api/auth/me answers as this user, or 401 when null. */
export function signedInAs(me: MeResponse | null) {
  return http.get('/api/auth/me', () =>
    me ? HttpResponse.json(me) : problem(401, 'UNAUTHENTICATED', 'You are not signed in.'),
  );
}
