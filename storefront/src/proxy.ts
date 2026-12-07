import { NextResponse, type NextRequest } from 'next/server';
import { apiToken, apiUrl, tokenHeader, visitorHeader } from './lib/api';

/**
 * Passes the public API (and, from M12, the shop API) on to the .NET API, so the browser only
 * ever talks to the storefront's own origin. Nothing else under /api is passed on: cookies are
 * not kept apart by port, so the back office's endpoints must not be reachable from here.
 *
 * The API sees every request from here coming from the storefront's one address, so the request
 * carries the storefront's token and names the visitor, whom the API's public limit counts. The
 * visitor is the last address in X-Forwarded-For: Next.js fills it from the connection when it is
 * missing, and a proxy in front adds the address it saw last. With no proxy in front a visitor
 * can send the header and name any address, so the limit there slows a visitor down rather than
 * stops one. Cookies are not passed on: the public API does not read them.
 */
export function proxy(request: NextRequest) {
  const target = new URL(request.nextUrl.pathname + request.nextUrl.search, apiUrl());
  const headers = new Headers(request.headers);
  headers.delete('cookie');
  headers.delete(tokenHeader);
  headers.delete(visitorHeader);
  const token = apiToken();
  if (token) {
    headers.set(tokenHeader, token);
    headers.set(visitorHeader, visitorAddress(request));
  }

  return NextResponse.rewrite(target, { request: { headers } });
}

export const config = {
  matcher: ['/api/public/:path*'],
};

/** The last address in X-Forwarded-For, or "unknown". */
export function visitorAddress(request: NextRequest): string {
  const forwarded = request.headers.get('x-forwarded-for') ?? '';
  const last = forwarded.split(',').at(-1)?.trim();
  return last || 'unknown';
}
