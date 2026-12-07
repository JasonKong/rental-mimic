import type { NextConfig } from 'next';

const nextConfig: NextConfig = {
  // A self-contained server for the container image (node server.js).
  output: 'standalone',
  // 'use cache' with cache tags: pages render per request from cached API reads, and the API
  // tells the storefront which tags to drop (see src/app/hooks/revalidate).
  cacheComponents: true,
  partialPrefetching: true,
  poweredByHeader: false,
  // The API stores each picture at the size the storefront shows; there is nothing to optimise.
  images: { unoptimized: true },
};

export default nextConfig;
