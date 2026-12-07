import { NextResponse, type NextRequest } from 'next/server';

/**
 * Passes the public API (and, from M12, the shop API) on to the .NET API, so the browser only
 * ever talks to the storefront's own origin. Nothing else under /api is passed on: cookies are
 * not kept apart by port, so the back office's endpoints must not be reachable from here. The
 * API's address is read when the request arrives, so one image runs anywhere.
 */
export function proxy(request: NextRequest) {
  const target = new URL(request.nextUrl.pathname + request.nextUrl.search, apiUrl());
  return NextResponse.rewrite(target);
}

export const config = {
  matcher: ['/api/public/:path*'],
};

function apiUrl() {
  return process.env.API_URL ?? 'http://localhost:5180';
}
