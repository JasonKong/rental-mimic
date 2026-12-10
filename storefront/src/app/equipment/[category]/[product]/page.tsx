import type { Metadata } from 'next';
import Image from 'next/image';
import { notFound, permanentRedirect } from 'next/navigation';
import { Breadcrumbs } from '@/components/Breadcrumbs';
import { JsonLd } from '@/components/JsonLd';
import { FromPrice, FromPricesProvider } from '@/components/catalogue/FromPrices';
import { BookingPanel } from '@/components/booking/BookingPanel';
import { getBranches } from '@/lib/branches';
import { getProduct, productHref } from '@/lib/catalogue';
import { pageMetadata, siteUrl } from '@/lib/site';
import { productJsonLd } from '@/lib/structuredData';

interface ProductPageProps {
  params: Promise<{ category: string; product: string }>;
}

export async function generateMetadata({ params }: ProductPageProps): Promise<Metadata> {
  const product = await getProduct((await params).product);
  if (product === null) {
    return { title: 'Product not found' };
  }

  return pageMetadata({
    title: `${product.name} hire`,
    description:
      product.description || `${product.name} for hire from Mimic Hire, a made-up hire company.`,
    path: productHref(product),
    image: product.images[0] ?? null,
  });
}

/**
 * A product: its pictures, description and specifications, at the URL of its own subcategory,
 * and the booking panel (M13). The page is the same for every visitor and its reads are cached;
 * the panel asks for availability, prices and the cart from the browser.
 */
export default async function ProductPage({ params }: ProductPageProps) {
  const { category, product: slug } = await params;
  const product = await getProduct(slug);
  if (product === null) {
    notFound();
  }

  // One page per product: under any other category, the address moves to its own (308).
  if (product.category.slug !== category) {
    permanentRedirect(productHref(product));
  }

  const [main, ...more] = product.images;
  const [site, branches] = await Promise.all([siteUrl(), getBranches()]);

  return (
    <>
      <JsonLd data={productJsonLd(product, site)} />
      <Breadcrumbs
        trail={[
          { label: 'Home', href: '/' },
          { label: 'Equipment', href: '/equipment' },
          { label: product.topCategory.name, href: `/equipment/${product.topCategory.slug}` },
          { label: product.category.name, href: `/equipment/${product.category.slug}` },
          { label: product.name },
        ]}
      />
      <div className="mt-6 grid gap-10 lg:grid-cols-2">
        <div>
          {main ? (
            <Image
              unoptimized
              src={main.url}
              alt={main.altText}
              width={main.width}
              height={main.height}
              priority
              className="w-full rounded"
            />
          ) : (
            <div className="flex aspect-[4/3] items-center justify-center rounded bg-brand-50 text-brand-700">
              No picture yet
            </div>
          )}
          {more.length > 0 && (
            <ul className="mt-4 grid grid-cols-3 gap-3" aria-label="More pictures">
              {more.map((image) => (
                <li key={image.url}>
                  <Image
                    unoptimized
                    src={image.url}
                    alt={image.altText}
                    width={image.width}
                    height={image.height}
                    className="w-full rounded"
                  />
                </li>
              ))}
            </ul>
          )}
        </div>
        <div>
          <h1 className="text-3xl font-bold">{product.name}</h1>
          <p className="mt-1 text-brand-700">{product.category.name}</p>
          <FromPricesProvider slugs={[product.slug]}>
            <FromPrice slug={product.slug} />
          </FromPricesProvider>
          {product.description && <p className="mt-4 whitespace-pre-line">{product.description}</p>}
          <section aria-labelledby="specifications" className="mt-8">
            <h2 id="specifications" className="text-xl font-semibold">
              Specifications
            </h2>
            {product.specs.length === 0 ? (
              <p className="mt-2">No specifications are listed.</p>
            ) : (
              <dl className="mt-2 grid grid-cols-[auto_1fr] gap-x-6 gap-y-1">
                {product.specs.map((spec) => (
                  <div key={spec.name} className="contents">
                    <dt className="font-medium">{spec.name}</dt>
                    <dd>{spec.value}</dd>
                  </div>
                ))}
              </dl>
            )}
          </section>
          <BookingPanel
            product={{ slug: product.slug, name: product.name }}
            branches={branches}
            path={productHref(product)}
          />
        </div>
      </div>
    </>
  );
}
