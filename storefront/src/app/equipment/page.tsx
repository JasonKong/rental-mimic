import type { Metadata } from 'next';
import Link from 'next/link';
import { Breadcrumbs } from '@/components/Breadcrumbs';
import { getCategories } from '@/lib/catalogue';
import { pageMetadata } from '@/lib/site';

export const metadata: Metadata = pageMetadata({
  title: 'Equipment',
  description:
    'Everything Mimic Hire, a made-up hire company, lists for hire, by category: earthmoving, access, power and more.',
  path: '/equipment',
});

export default async function EquipmentPage() {
  const categories = await getCategories();

  return (
    <>
      <Breadcrumbs trail={[{ label: 'Home', href: '/' }, { label: 'Equipment' }]} />
      <h1 className="mt-4 text-3xl font-bold">Equipment</h1>
      {categories.length === 0 ? (
        <p className="mt-6">No equipment is listed at the moment.</p>
      ) : (
        <ul className="mt-6 grid gap-6 sm:grid-cols-2 lg:grid-cols-3">
          {categories.map((category) => (
            <li key={category.slug} className="rounded border border-brand-100 p-4">
              <h2 className="text-xl font-semibold">
                <Link
                  href={`/equipment/${category.slug}`}
                  className="text-brand-700 underline hover:text-brand-600"
                >
                  {category.name}
                </Link>
              </h2>
              <ul className="mt-2 space-y-1">
                {category.children.map((child) => (
                  <li key={child.slug}>
                    <Link
                      href={`/equipment/${child.slug}`}
                      className="underline hover:text-brand-600"
                    >
                      {child.name}
                    </Link>{' '}
                    <span className="text-sm text-brand-700">({child.productCount})</span>
                  </li>
                ))}
              </ul>
            </li>
          ))}
        </ul>
      )}
    </>
  );
}
