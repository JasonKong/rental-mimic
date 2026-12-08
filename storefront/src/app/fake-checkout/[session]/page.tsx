import type { Metadata } from 'next';
import { FakeCheckoutPanel } from '@/components/payments/FakeCheckoutPanel';

type Params = Promise<{ session: string }>;

/**
 * The fake payment provider's checkout page (M14), for development, CI and a demo without
 * Stripe's keys. It is a customer's own page: kept out of search engines and rendered for each
 * request; the session is read from the browser.
 */
export const metadata: Metadata = {
  title: 'Test payment',
  robots: { index: false, follow: false },
};

export const dynamic = 'force-dynamic';

export default async function FakeCheckoutPage({ params }: { params: Params }) {
  const { session } = await params;
  return (
    <div className="max-w-xl">
      <FakeCheckoutPanel session={session} />
    </div>
  );
}
