import type { Metadata } from 'next';
import Link from 'next/link';

/**
 * The head of every missing page, which is all a visitor without JavaScript gets (see the design).
 * Next.js adds the noindex itself.
 */
export const metadata: Metadata = { title: 'Page not found' };

export default function NotFound() {
  return (
    <section className="py-12">
      <h1 className="text-3xl font-bold">Page not found</h1>
      <p className="mt-4">
        The page you asked for is not here. It may have moved, or the equipment may no longer be
        listed.
      </p>
      <p className="mt-6">
        <Link href="/equipment" className="font-semibold text-brand-700 underline">
          Browse equipment
        </Link>
      </p>
    </section>
  );
}
