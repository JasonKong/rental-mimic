import type { Metadata } from 'next';
import Link from 'next/link';
import { FromPricesProvider } from '@/components/catalogue/FromPrices';
import {
  ChoiceItem,
  ChoiceSummary,
  ListChoiceForm,
  ListChoiceProvider,
} from '@/components/catalogue/ListChoice';
import { Pager } from '@/components/Pager';
import { ProductCard } from '@/components/ProductCard';
import {
  getCategories,
  filterFrom,
  getAvailableProducts,
  getProducts,
  maxSearchLength,
  pageFrom,
  pageSize,
  searchFrom,
} from '@/lib/catalogue';
import { getBranches } from '@/lib/branches';
import { pageMetadata } from '@/lib/site';

interface SearchPageProps {
  searchParams: Promise<Record<string, string | string[] | undefined>>;
}

/** A search's results are not for search engines to list (M18). */
export async function generateMetadata({ searchParams }: SearchPageProps): Promise<Metadata> {
  const search = searchFrom((await searchParams).q);
  return pageMetadata({
    title: search === undefined ? 'Search the equipment' : `Search: ${search}`,
    description: 'Search all of the equipment Mimic Hire, a made-up hire company, has for hire.',
    path: '/search',
    noIndex: true,
  });
}

/** Products from every category that match a search, best matches first, a page at a time. */
export default async function SearchPage({ searchParams }: SearchPageProps) {
  const query = await searchParams;
  const search = searchFrom(query.q);
  const page = pageFrom(query.page);
  const filter = filterFrom(query);
  const free =
    search === undefined || !filter
      ? null
      : await getAvailableProducts(filter, undefined, page, search);
  const filtered = free !== null;
  const products =
    search === undefined ? null : (free ?? (await getProducts(undefined, page, search)));
  const branches = products === null ? [] : await getBranches();
  const categories = products === null ? await getCategories() : [];
  const pages = products === null ? 1 : Math.max(1, Math.ceil(products.total / pageSize));

  return (
    <>
      <h1 className="text-3xl font-bold">Search the equipment</h1>
      <form
        method="get"
        action="/search"
        role="search"
        className="mt-6 flex flex-wrap items-end gap-2"
      >
        <label className="flex flex-col text-sm font-medium">
          What do you need?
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
      </form>

      {products !== null && (
        <>
          <ListChoiceForm branches={branches} />
          <noscript>
            <p className="mt-2 text-sm">Choosing dates to see what is free needs JavaScript.</p>
          </noscript>
        </>
      )}

      {products === null ? (
        <section aria-labelledby="browse" className="mt-8">
          <h2 id="browse" className="text-xl font-semibold">
            Or browse by kind
          </h2>
          <ul className="mt-3 flex flex-wrap gap-2">
            {categories.map((category) => (
              <li key={category.slug}>
                <Link
                  href={`/equipment/${category.slug}`}
                  className="inline-block rounded-full border border-brand-600 px-3 py-1 text-sm text-brand-700 hover:bg-brand-50"
                >
                  {category.name} ({category.productCount})
                </Link>
              </li>
            ))}
          </ul>
        </section>
      ) : (
        <section aria-labelledby="results" className="mt-6">
          <h2 id="results" className="sr-only">
            Results
          </h2>
          <p aria-live="polite">
            {filtered
              ? freeSummaryOf(products.total, search ?? '')
              : summaryOf(products.total, search ?? '')}
          </p>
          {products.items.length === 0 ? (
            products.total > 0 && (
              <p className="mt-4">
                There is no page {page}.{' '}
                <Link href={`/search?q=${encodeURIComponent(search ?? '')}`} className="underline">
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
            path="/search"
            page={page}
            pages={pages}
            search={search}
            filter={filtered ? filter : null}
          />
        </section>
      )}
    </>
  );
}

function summaryOf(total: number, search: string): string {
  const count = total === 1 ? '1 product matches' : `${total} products match`;
  return total === 0 ? `No products match "${search}".` : `${count} "${search}".`;
}

function freeSummaryOf(total: number, search: string): string {
  const count = total === 1 ? '1 product matching' : `${total} products matching`;
  return total === 0
    ? `Nothing matching "${search}" is free for these dates.`
    : `${count} "${search}" ${total === 1 ? 'is' : 'are'} free for these dates.`;
}
