import type { NextConfig } from 'next';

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
};

export default nextConfig;
