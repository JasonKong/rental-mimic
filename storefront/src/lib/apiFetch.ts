import { apiToken, apiUrl, tokenHeader } from './api';

/**
 * The generated client's fetch. On the server it calls the API directly with the storefront's
 * token, so the API does not count the storefront's own reads against one address; in the
 * browser it calls the storefront's origin, whose proxy passes /api/public and /api/shop on (M12).
 * Every status comes back as `{ data, status, headers }`, so a caller can tell a 404 from a
 * failure; in the browser a request that gets no answer at all comes back as status 0, so a form
 * can say so instead of waiting for ever.
 */
export async function apiFetch<T>(url: string, init: RequestInit = {}): Promise<T> {
  const headers = new Headers(init.headers);
  headers.set('Accept', 'application/json');
  let target = url;
  if (typeof window === 'undefined') {
    const resolved = new URL(url, apiUrl());
    // A slug from the address bar goes into the path; one like "../x" must not reach past the public API.
    if (!resolved.pathname.startsWith('/api/public/')) {
      throw new Error(`Only the public API is called from here, not ${resolved.pathname}.`);
    }
    target = resolved.toString();
    const token = apiToken();
    if (token) {
      headers.set(tokenHeader, token);
    }
  }

  let response: Response;
  try {
    response = await fetch(target, { ...init, headers });
  } catch (error) {
    if (typeof window === 'undefined') {
      throw error;
    }

    return { data: undefined, status: 0, headers: new Headers() } as T;
  }

  const text = [204, 205, 304].includes(response.status) ? '' : await response.text();
  const data: unknown = text ? JSON.parse(text) : undefined;
  return { data, status: response.status, headers: response.headers } as T;
}
