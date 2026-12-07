import type { PublicProduct } from '@/api/model';
import { productHref } from './catalogue';

/**
 * A product as schema.org's `Product`, for search engines: its name, description, address,
 * pictures, category and specifications. No price or offer: a price depends on the branch and
 * the period (M13).
 */
export function productJsonLd(product: PublicProduct, site: URL): Record<string, unknown> {
  const at = (path: string) => new URL(path, site).href;
  return {
    '@context': 'https://schema.org',
    '@type': 'Product',
    name: product.name,
    ...(product.description ? { description: product.description } : {}),
    url: at(productHref(product)),
    ...(product.images.length > 0 ? { image: product.images.map((image) => at(image.url)) } : {}),
    category: `${product.topCategory.name} > ${product.category.name}`,
    ...(product.specs.length > 0
      ? {
          additionalProperty: product.specs.map((spec) => ({
            '@type': 'PropertyValue',
            name: spec.name,
            value: spec.value,
          })),
        }
      : {}),
  };
}

/**
 * JSON for a `<script type="application/ld+json">`. `<` is escaped so that no text in the data,
 * such as `</script>`, can end the script early.
 */
export function jsonLdText(data: unknown): string {
  return JSON.stringify(data).replace(/</g, '\\u003c');
}
