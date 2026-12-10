import type { Metadata } from 'next';
import Link from 'next/link';
import { pageMetadata } from '@/lib/site';

export const metadata: Metadata = pageMetadata({
  title: 'Deposits and cancelling',
  description:
    'The deposit, how long a hold lasts and how to cancel an online order at Mimic Hire, a made-up company.',
  path: '/deposits',
});

export default function DepositsPage() {
  return (
    <article className="max-w-3xl">
      <h1 className="text-3xl font-bold">Deposits and cancelling</h1>
      <p className="mt-4">
        Mimic Hire is a made-up company in a practice project. These are the rules it uses for an
        order placed online.
      </p>

      <h2 className="mt-8 text-xl font-semibold">How long a hold lasts</h2>
      <p className="mt-2">
        When you add something to your cart it is held for 15 minutes, so nobody else can take it
        while you decide. If time runs out, your cart tells you, and you can hold it again if it is
        still free.
      </p>

      <h2 className="mt-8 text-xl font-semibold">The deposit</h2>
      <p className="mt-2">
        An online order needs a deposit of 20% of its total, at least 50 in the branch&apos;s
        currency, and never more than the total. It is paid on the payment provider&apos;s page when
        you place the order. Pay within 30 minutes: an order whose deposit is not paid in time is
        cancelled, and its equipment goes back on offer.
      </p>

      <h2 className="mt-8 text-xl font-semibold">Cancelling</h2>
      <p className="mt-2">
        You can cancel an online order from your orders until 24 hours before the pickup. The
        deposit you paid is refunded in full, to the card you paid with; if the refund does not go
        through straight away, we keep trying. Closer to the pickup, call the branch.
      </p>

      <h2 className="mt-8 text-xl font-semibold">What the deposit is for</h2>
      <p className="mt-2">
        The deposit is part of your payment, not extra: it comes off what you owe when the order is
        settled after the return (see{' '}
        <Link href="/how-hiring-works" className="underline hover:text-brand-600">
          how hiring works
        </Link>
        ).
      </p>
    </article>
  );
}
