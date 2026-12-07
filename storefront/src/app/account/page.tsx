import type { Metadata } from 'next';
import Link from 'next/link';
import { AccountPanel } from '@/components/account/AccountPanel';

export const metadata: Metadata = { title: 'Your account' };

type Search = Promise<Record<string, string | string[] | undefined>>;

export default async function AccountPage({ searchParams }: { searchParams: Search }) {
  const { confirmed } = await searchParams;
  return (
    <>
      <h1 className="mb-4 text-3xl font-bold">Your account</h1>
      <nav aria-label="Your bookings" className="mb-8">
        <ul className="flex gap-6 text-sm font-medium">
          <li>
            <Link href="/account/orders" className="underline">
              Your orders
            </Link>
          </li>
          <li>
            <Link href="/cart" className="underline">
              Your cart
            </Link>
          </li>
        </ul>
      </nav>
      <AccountPanel confirmed={confirmed === '1'} />
    </>
  );
}
