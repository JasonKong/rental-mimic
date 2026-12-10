import type { MetadataRoute } from 'next';
import { getBranches } from '@/lib/branches';
import { getAllProducts, getCategories, productHref } from '@/lib/catalogue';
import { siteUrl } from '@/lib/site';

/**
 * Every page worth finding: the home page, the equipment and its categories, the active products,
 * the branches and the short pages. Without dates: the public API does not say when a
 * product last changed.
 */
export default async function sitemap(): Promise<MetadataRoute.Sitemap> {
  const site = await siteUrl();
  const [categories, products, branches] = await Promise.all([
    getCategories(),
    getAllProducts(),
    getBranches(),
  ]);
  const paths = [
    '/',
    '/equipment',
    ...categories.flatMap((top) => [top, ...top.children]).map((c) => `/equipment/${c.slug}`),
    ...products.map(productHref),
    '/branches',
    ...branches.map((branch) => `/branches/${branch.slug}`),
    '/how-hiring-works',
    '/deposits',
    '/privacy',
    '/terms',
  ];

  return paths.map((path) => ({ url: new URL(path, site).href }));
}
