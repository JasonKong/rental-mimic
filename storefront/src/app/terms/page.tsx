import type { Metadata } from 'next';
import { pageMetadata } from '@/lib/site';

export const metadata: Metadata = pageMetadata({
  title: 'Terms',
  description: 'The terms of use of the Mimic Hire website, a made-up company.',
  path: '/terms',
});

export default function TermsPage() {
  return (
    <article className="max-w-3xl">
      <h1 className="text-3xl font-bold">Terms</h1>
      <p className="mt-4">
        Mimic Hire is a made-up company in a practice project. The equipment, branches, prices and
        people on this site are invented, and nothing shown here can be hired.
      </p>
      <h2 className="mt-8 text-xl font-semibold">Using the site</h2>
      <p className="mt-2">
        You may browse and link to any page. Please do not overload the site: the public pages limit
        how many requests one address may make each minute.
      </p>
    </article>
  );
}
