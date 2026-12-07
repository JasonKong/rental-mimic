import type { Metadata } from 'next';
import Link from 'next/link';
import { notFound } from 'next/navigation';
import { getBranch } from '@/lib/branches';
import { formatDate, formatTime, telHref, weekDays } from '@/lib/format';

interface BranchPageProps {
  params: Promise<{ branch: string }>;
}

export async function generateMetadata({ params }: BranchPageProps): Promise<Metadata> {
  const branch = await getBranch((await params).branch);
  if (branch === null) {
    return { title: 'Branch not found' };
  }

  return {
    title: `${branch.name} branch`,
    description: `Opening hours, closures, address and phone number of Mimic Hire ${branch.name}, ${branch.city}.`,
  };
}

/** One branch: where it is, its hours on its own clock, and the days it is closed soon. */
export default async function BranchPage({ params }: BranchPageProps) {
  const branch = await getBranch((await params).branch);
  if (branch === null) {
    notFound();
  }

  const hours = new Map(branch.openingHours.map((day) => [day.dayOfWeek, day]));

  return (
    <>
      <nav aria-label="Breadcrumb" className="text-sm">
        <ol className="flex gap-2">
          <li>
            <Link href="/branches" className="underline hover:text-brand-600">
              Branches
            </Link>
            <span aria-hidden="true"> ›</span>
          </li>
          <li aria-current="page">{branch.name}</li>
        </ol>
      </nav>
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
