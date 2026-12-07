import type { NextConfig } from 'next';

/**
 * The API's content security policy (M6) with one difference: scripts may be inline, because
 * Next.js writes each page's data into inline scripts. A nonce would avoid that, but it would make
 * every response unique and is not needed here: nothing renders HTML from data, and React escapes
 * text. In development, React's fast refresh also needs eval.
 */
const contentSecurityPolicy = [
  "default-src 'self'",
  `script-src 'self' 'unsafe-inline'${process.env.NODE_ENV === 'development' ? " 'unsafe-eval'" : ''}`,
  "style-src 'self' 'unsafe-inline'",
  "img-src 'self' data:",
  "font-src 'self'",
  "connect-src 'self'",
  "object-src 'none'",
  "base-uri 'none'",
  "form-action 'self'",
  "frame-ancestors 'none'",
].join('; ');

/** The API's security headers (M6), on every response. */
const securityHeaders = [
  { key: 'Content-Security-Policy', value: contentSecurityPolicy },
  { key: 'X-Content-Type-Options', value: 'nosniff' },
  { key: 'X-Frame-Options', value: 'DENY' },
  { key: 'Referrer-Policy', value: 'no-referrer' },
  { key: 'Cross-Origin-Opener-Policy', value: 'same-origin' },
  { key: 'Cross-Origin-Resource-Policy', value: 'same-origin' },
  {
    key: 'Permissions-Policy',
    value: 'camera=(), microphone=(), geolocation=(), payment=(), usb=()',
  },
];

const nextConfig: NextConfig = {
  // A self-contained server for the container image (node server.js).
  output: 'standalone',
  // Pages render per request from cached API reads (src/lib/cache.ts), and the API tells the
  // storefront which cache tags to drop. Nothing is prerendered at build time, when the API is not
  // there, and every page arrives whole, without parts streamed in by script.
  poweredByHeader: false,
  // In development, log each API read and whether the cache answered it.
  logging: { fetches: { fullUrl: true } },
  // The API stores each picture at the size the storefront shows; there is nothing to optimise.
  images: { unoptimized: true },
  headers: async () => [{ source: '/:path*', headers: securityHeaders }],
};

export default nextConfig;
