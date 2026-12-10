import type { Metadata } from 'next';
import { notFound } from 'next/navigation';
import Link from 'next/link';
import { Breadcrumbs } from '@/components/Breadcrumbs';
import { getBranch } from '@/lib/branches';
import { getCategories } from '@/lib/catalogue';
import { formatDate, formatTime, telHref, weekDays } from '@/lib/format';
import { pageMetadata } from '@/lib/site';

interface BranchPageProps {
  params: Promise<{ branch: string }>;
}

export async function generateMetadata({ params }: BranchPageProps): Promise<Metadata> {
  const branch = await getBranch((await params).branch);
  if (branch === null) {
    return { title: 'Branch not found' };
  }

  return pageMetadata({
    title: `${branch.name} branch`,
    description: `Opening hours, closures, address and phone number of Mimic Hire ${branch.name}, ${branch.city}.`,
    path: `/branches/${branch.slug}`,
  });
}

/** One branch: where it is, its hours on its own clock, and the days it is closed soon. */
export default async function BranchPage({ params }: BranchPageProps) {
  const branch = await getBranch((await params).branch);
  if (branch === null) {
    notFound();
  }

  const hours = new Map(branch.openingHours.map((day) => [day.dayOfWeek, day]));
  const categories = await getCategories();

  return (
    <>
      <Breadcrumbs
        trail={[
          { label: 'Home', href: '/' },
          { label: 'Branches', href: '/branches' },
          { label: branch.name },
        ]}
      />
      <h1 className="mt-4 text-3xl font-bold">{branch.name}</h1>
      <p className="mt-1 text-brand-700">{branch.region}</p>

      <div className="mt-8 grid gap-10 md:grid-cols-2">
        <section aria-labelledby="contact">
          <h2 id="contact" className="text-xl font-semibold">
            Address and phone
          </h2>
          <address className="mt-2 not-italic">
            {branch.addressLine}
            <br />
            {branch.city} {branch.postcode}
          </address>
          <p className="mt-2">
            Phone:{' '}
            <a href={telHref(branch.phone)} className="underline hover:text-brand-600">
              {branch.phone}
            </a>
          </p>
        </section>

        <section aria-labelledby="hours">
          <h2 id="hours" className="text-xl font-semibold">
            Opening hours
          </h2>
          <table className="mt-2 w-full max-w-sm text-left">
            <tbody>
              {weekDays.map((day) => {
                const open = hours.get(day);
                return (
                  <tr key={day} className="border-b border-brand-100">
                    <th scope="row" className="py-1 pr-4 font-medium">
                      {day}
                    </th>
                    <td className="py-1">
                      {open === undefined
                        ? 'Closed'
                        : `${formatTime(open.opensAt)} to ${formatTime(open.closesAt)}`}
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </section>
      </div>

      <section aria-labelledby="hire" className="mt-10">
        <h2 id="hire" className="text-xl font-semibold">
          Hire from {branch.name}
        </h2>
        <p className="mt-2">
          Choose {branch.name} when you check the dates on a product to see what it has free here.
          Not sure how it works?{' '}
          <Link href="/how-hiring-works" className="underline hover:text-brand-600">
            Read how hiring works
          </Link>
          .
        </p>
        <ul className="mt-3 flex flex-wrap gap-2">
          {categories.map((category) => (
            <li key={category.slug}>
              <Link
                href={`/equipment/${category.slug}`}
                className="inline-block rounded-full border border-brand-600 px-3 py-1 text-sm text-brand-700 hover:bg-brand-50"
              >
                {category.name}
              </Link>
            </li>
          ))}
        </ul>
      </section>

      <section aria-labelledby="closures" className="mt-10">
        <h2 id="closures" className="text-xl font-semibold">
          Closed in the next eight weeks
        </h2>
        {branch.closures.length === 0 ? (
          <p className="mt-2">No closures in the next eight weeks.</p>
        ) : (
          <ul className="mt-2 list-disc pl-6">
            {branch.closures.map((closure) => (
              <li key={closure.date}>
                <time dateTime={closure.date}>{formatDate(closure.date)}</time>: {closure.reason}
              </li>
            ))}
          </ul>
        )}
      </section>
    </>
  );
}
