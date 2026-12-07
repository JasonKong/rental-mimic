import type { Metadata } from 'next';
import { CartPanel } from '@/components/booking/CartPanel';
import { getBranches } from '@/lib/branches';

/**
 * The customer's cart (M13). Like the account pages it is their own: kept out of search engines
 * and rendered for each request. The cart itself is read from the browser.
 */
export const metadata: Metadata = {
  title: 'Your cart',
  robots: { index: false, follow: false },
};

export const dynamic = 'force-dynamic';

export default async function CartPage() {
  const branches = await getBranches();
  return (
    <div className="max-w-4xl">
      <h1 className="mb-6 text-3xl font-bold">Your cart</h1>
      <CartPanel branches={branches} />
    </div>
  );
}
