import type { Metadata } from 'next';
import Link from 'next/link';
import { getBranches } from '@/lib/branches';
import { getCategories } from '@/lib/catalogue';
import { defaultDescription, pageMetadata } from '@/lib/site';

export const metadata: Metadata = pageMetadata({ description: defaultDescription, path: '/' });

export default async function HomePage() {
  const [categories, branches] = await Promise.all([getCategories(), getBranches()]);

  return (
    <>
      <section className="py-8">
        <h1 className="text-4xl font-bold tracking-tight">
          Equipment for the job, from a branch near you
        </h1>
        <p className="mt-4 max-w-2xl text-lg">
          Diggers, lifts, compactors and more, at branches across New Zealand and Australia.
        </p>
      </section>

      <section aria-labelledby="equipment" className="mt-4">
        <h2 id="equipment" className="text-2xl font-semibold">
          Equipment
        </h2>
        {categories.length === 0 ? (
          <p className="mt-4">No equipment is listed at the moment.</p>
        ) : (
          <ul className="mt-4 grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
            {categories.map((category) => (
              <li key={category.slug}>
                <Link
                  href={`/equipment/${category.slug}`}
                  className="block h-full rounded border border-brand-100 p-4 hover:border-brand-600"
                >
                  <span className="text-lg font-semibold text-brand-700 underline">
                    {category.name}
                  </span>{' '}
                  <span className="mt-1 block text-sm">{countOf(category.productCount)}</span>
                </Link>
              </li>
            ))}
          </ul>
        )}
        <p className="mt-4">
          <Link href="/equipment" className="font-semibold text-brand-700 underline">
            All equipment
          </Link>
        </p>
      </section>

      <section aria-labelledby="branches" className="mt-12">
        <h2 id="branches" className="text-2xl font-semibold">
          Branches
        </h2>
        <ul className="mt-4 flex flex-wrap gap-x-6 gap-y-2">
          {branches.map((branch) => (
            <li key={branch.slug}>
              <Link href={`/branches/${branch.slug}`} className="underline hover:text-brand-600">
                {branch.name}
              </Link>
            </li>
          ))}
        </ul>
      </section>
    </>
  );
}

function countOf(products: number): string {
  return products === 1 ? '1 product' : `${products} products`;
}
