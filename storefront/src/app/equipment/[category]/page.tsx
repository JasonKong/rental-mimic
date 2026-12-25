import type { Metadata } from 'next';
import Link from 'next/link';
import { notFound } from 'next/navigation';
import { Breadcrumbs, type Crumb } from '@/components/Breadcrumbs';
import { Pager } from '@/components/Pager';
import { FromPricesProvider } from '@/components/catalogue/FromPrices';
import {
  ChoiceItem,
  ChoiceSummary,
  ListChoiceForm,
  ListChoiceProvider,
} from '@/components/catalogue/ListChoice';
import { ProductCard } from '@/components/ProductCard';
import {
  findCategory,
  filterFrom,
  getAvailableProducts,
  getProducts,
  maxSearchLength,
  pageFrom,
  searchFrom,
  type CategoryPlace,
} from '@/lib/catalogue';
import { getBranches } from '@/lib/branches';
import { pageMetadata } from '@/lib/site';

interface CategoryPageProps {
  params: Promise<{ category: string }>;
  searchParams: Promise<Record<string, string | string[] | undefined>>;
}

/**
 * Each page of a category is a page of its own for search engines; a search's results are not
 * listed, and point to the category itself.
 */
export async function generateMetadata({
  params,
  searchParams,
}: CategoryPageProps): Promise<Metadata> {
  const place = await findCategory((await params).category);
  if (place === null) {
    return { title: 'Category not found' };
  }

  const { category, parent } = place;
  const query = await searchParams;
  const search = searchFrom(query.q);
  const page = pageFrom(query.page);
  const path = `/equipment/${category.slug}`;
  return pageMetadata({
    title: parent === null ? category.name : `${category.name} · ${parent.name}`,
    description: `${category.name} for hire from Mimic Hire, a made-up hire company: ${category.productCount} to choose from.`,
    path: search === undefined && page > 1 ? `${path}?page=${page}` : path,
    noIndex: search !== undefined,
  });
}

/** A category's products a page at a time, with its subcategories when it is a top-level one. */
export default async function CategoryPage({ params, searchParams }: CategoryPageProps) {
  const place = await findCategory((await params).category);
  if (place === null) {
    notFound();
  }

  const query = await searchParams;
  const search = searchFrom(query.q);
  const page = pageFrom(query.page);
  const { category, children } = place;
  const path = `/equipment/${category.slug}`;
  const filter = filterFrom(query);
  const free = filter ? await getAvailableProducts(filter, category.slug, page, search) : null;
  const filtered = free !== null;
  const products = free ?? (await getProducts(category.slug, page, search));
  const branches = await getBranches();
  const pages = Math.max(1, Math.ceil(products.total / products.pageSize));

  return (
    <>
      <Breadcrumbs trail={trailOf(place)} />
      <h1 className="mt-4 text-3xl font-bold">{category.name}</h1>

      {children.length > 0 && (
        <nav aria-label={`Kinds of ${category.name.toLowerCase()}`} className="mt-4">
          <ul className="flex flex-wrap gap-2">
            {children.map((child) => (
              <li key={child.slug}>
                <Link
                  href={`/equipment/${child.slug}`}
                  className="inline-block rounded-full border border-brand-600 px-3 py-1 text-sm text-brand-700 hover:bg-brand-50"
                >
                  {child.name} ({child.productCount})
                </Link>
              </li>
            ))}
          </ul>
        </nav>
      )}

      <form
        method="get"
        action={path}
        role="search"
        className="mt-6 flex flex-wrap items-end gap-2"
      >
        <label className="flex flex-col text-sm font-medium">
          Search {category.name.toLowerCase()}
          <input
            type="search"
            name="q"
            defaultValue={search}
            maxLength={maxSearchLength}
            className="mt-1 w-72 rounded border border-brand-600 px-3 py-2 text-base"
          />
        </label>
        <button
          type="submit"
          className="rounded bg-brand-600 px-4 py-2 font-semibold text-white hover:bg-brand-700"
        >
          Search
        </button>
        {search && (
          <Link href={path} className="px-2 py-2 underline">
            Clear the search
          </Link>
        )}
      </form>

      <ListChoiceForm branches={branches} />
      <noscript>
        <p className="mt-2 text-sm">Choosing dates to see what is free needs JavaScript.</p>
      </noscript>

      <section aria-labelledby="products" className="mt-6">
        <h2 id="products" className="sr-only">
          Products
        </h2>
        <p aria-live="polite">
          {filtered ? freeSummaryOf(products.total) : summaryOf(products.total, search)}
        </p>
        {products.items.length === 0 ? (
          products.total > 0 && (
            <p className="mt-4">
              There is no page {page}.{' '}
              <Link href={path} className="underline">
                Go to the first page
              </Link>
              .
            </p>
          )
        ) : (
          <ListChoiceProvider slugs={products.items.map((product) => product.slug)}>
            <FromPricesProvider slugs={products.items.map((product) => product.slug)}>
              <ChoiceSummary />
              <ul className="mt-4 grid gap-6 sm:grid-cols-2 lg:grid-cols-3">
                {products.items.map((product) => (
                  <ChoiceItem key={product.slug} slug={product.slug}>
                    <ProductCard product={product} />
                  </ChoiceItem>
                ))}
              </ul>
            </FromPricesProvider>
          </ListChoiceProvider>
        )}
        <Pager
          path={path}
          page={page}
          pages={pages}
          search={search}
          filter={filtered ? filter : null}
        />
      </section>
    </>
  );
}

function trailOf({ category, parent }: CategoryPlace): Crumb[] {
  return [
    { label: 'Home', href: '/' },
    { label: 'Equipment', href: '/equipment' },
    ...(parent === null ? [] : [{ label: parent.name, href: `/equipment/${parent.slug}` }]),
    { label: category.name },
  ];
}

function summaryOf(total: number, search: string | undefined): string {
  const count = total === 1 ? '1 product' : `${total} products`;
  if (search === undefined) {
    return total === 0 ? 'No products are listed here at the moment.' : count;
  }

  return total === 0 ? `No products match "${search}".` : `${count} match "${search}".`;
}

function freeSummaryOf(total: number): string {
  if (total === 0) {
    return 'Nothing here is free for these dates.';
  }

  return total === 1
    ? '1 product is free for these dates.'
    : `${total} products are free for these dates.`;
}
