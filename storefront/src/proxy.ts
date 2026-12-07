import { NextResponse, type NextRequest } from 'next/server';
import { apiToken, apiUrl, tokenHeader, visitorHeader } from './lib/api';

/**
 * Passes the public API, and from M12 the shop API, on to the .NET API, so the browser only ever
 * talks to the storefront's own origin. Nothing else under /api is passed on: cookies are not kept
 * apart by port, so the back office's endpoints must not be reachable from here.
 *
 * The API sees every request from here coming from the storefront's one address, so the request
 * carries the storefront's token and names the visitor, whom the API's limits count. The visitor
 * is the last address in X-Forwarded-For: Next.js fills it from the connection when it is
 * missing, and a proxy in front adds the address it saw last. With no proxy in front a visitor
 * can send the header and name any address, so the limit there slows a visitor down rather than
 * stops one.
 *
 * The public API reads no cookies, so none go with it. The shop API gets the customer's session
 * cookie and nothing else: the back office's cookie, which the browser also sends to this host,
 * is dropped. The API's Set-Cookie comes back to the browser as it is.
 */
export function proxy(request: NextRequest) {
  const { pathname, search } = request.nextUrl;
  const target = new URL(pathname + search, apiUrl());
  const headers = new Headers(request.headers);
  headers.delete('cookie');
  headers.delete(tokenHeader);
  headers.delete(visitorHeader);
  const session = pathname.startsWith('/api/shop/')
    ? shopCookies(request.headers.get('cookie'))
    : '';
  if (session) {
    headers.set('cookie', session);
  }
  const token = apiToken();
  if (token) {
    headers.set(tokenHeader, token);
    headers.set(visitorHeader, visitorAddress(request));
  }

  return NextResponse.rewrite(target, { request: { headers } });
}

export const config = {
  matcher: ['/api/public/:path*', '/api/shop/:path*'],
};

/** The last address in X-Forwarded-For, or "unknown". */
export function visitorAddress(request: NextRequest): string {
  const forwarded = request.headers.get('x-forwarded-for') ?? '';
  const last = forwarded.split(',').at(-1)?.trim();
  return last || 'unknown';
}

/** The customer's session cookie, which ASP.NET Core splits into rm_shopC1, rm_shopC2… when it is large. */
const shopCookie = /^rm_shop(C\d+)?$/;

/** Only the customer's session cookies from a Cookie header, as they were sent, or "". */
export function shopCookies(header: string | null): string {
  return (header ?? '')
    .split(';')
    .map((pair) => pair.trim())
    .filter((pair) => shopCookie.test(pair.split('=', 1)[0] ?? ''))
    .join('; ');
}
