import type { Metadata } from 'next';
import Link from 'next/link';

export const metadata: Metadata = { title: 'Account closed' };

export default function ClosedPage() {
  return (
    <>
      <h1 className="mb-6 text-3xl font-bold">Your account is closed</h1>
      <p>
        You are signed out everywhere. If you want to hire again, a Mimic Hire branch can open your
        account again.
      </p>
      <p className="mt-4">
        <Link href="/branches" className="underline">
          Find a branch
        </Link>
      </p>
    </>
  );
}
