import type { MetadataRoute } from 'next';
import { indexingAllowed, siteUrl } from '@/lib/site';

/**
 * Crawlers may read every page and the product pictures, but not the API the browser reaches
 * through the storefront or the revalidate hook. A search's results are left to their own
 * `noindex`, which a crawler can only see if it may fetch the page. A site with `NO_INDEX=true`
 * (the public demo) disallows everything and names no sitemap.
 */
export default async function robots(): Promise<MetadataRoute.Robots> {
  const site = await siteUrl();
  if (!indexingAllowed()) {
    return { rules: { userAgent: '*', disallow: '/' } };
  }

  return {
    rules: {
      userAgent: '*',
      allow: ['/', '/api/public/images/'],
      disallow: ['/api/', '/hooks/'],
    },
    sitemap: new URL('/sitemap.xml', site).href,
  };
}
