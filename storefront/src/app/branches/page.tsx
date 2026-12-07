import type { Metadata } from 'next';
import Link from 'next/link';
import type { PublicBranchSummary } from '@/api/model';
import { getBranches } from '@/lib/branches';
import { telHref } from '@/lib/format';
import { pageMetadata } from '@/lib/site';

export const metadata: Metadata = pageMetadata({
  title: 'Branches',
  description:
    'Where to find Mimic Hire, a made-up hire company: its branches in New Zealand and Australia, with their addresses and phone numbers.',
  path: '/branches',
});

export default async function BranchesPage() {
  const branches = await getBranches();

  return (
    <>
      <h1 className="text-3xl font-bold">Branches</h1>
      <p className="mt-2 max-w-2xl">
        Pick up and return equipment at a branch. Each branch page has its opening hours and the
        days it is closed.
      </p>
      {branches.length === 0 ? (
        <p className="mt-8">No branches are open at the moment.</p>
      ) : (
        byRegion(branches).map(([region, list]) => (
          <section key={region} aria-labelledby={`region-${slugOf(region)}`} className="mt-10">
            <h2 id={`region-${slugOf(region)}`} className="text-2xl font-semibold">
              {region}
            </h2>
            <ul className="mt-4 grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
              {list.map((branch) => (
                <li key={branch.slug} className="rounded border border-brand-100 p-4">
                  <h3 className="text-lg font-semibold">
                    <Link
                      href={`/branches/${branch.slug}`}
                      className="text-brand-700 underline hover:text-brand-600"
                    >
                      {branch.name}
                    </Link>
                  </h3>
                  <address className="mt-2 not-italic">
                    {branch.addressLine}
                    <br />
                    {branch.city} {branch.postcode}
                  </address>
                  <p className="mt-2">
                    <a href={telHref(branch.phone)} className="underline hover:text-brand-600">
                      {branch.phone}
                    </a>
                  </p>
                </li>
              ))}
            </ul>
          </section>
        ))
      )}
    </>
  );
}

/** The branches in their regions, keeping the API's order. */
function byRegion(branches: PublicBranchSummary[]): [string, PublicBranchSummary[]][] {
  const regions = new Map<string, PublicBranchSummary[]>();
  for (const branch of branches) {
    regions.set(branch.region, [...(regions.get(branch.region) ?? []), branch]);
  }

  return [...regions];
}

function slugOf(text: string): string {
  return text.toLowerCase().replace(/[^a-z0-9]+/g, '-');
}
