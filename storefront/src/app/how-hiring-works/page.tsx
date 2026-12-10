import type { Metadata } from 'next';
import Link from 'next/link';
import { pageMetadata } from '@/lib/site';

export const metadata: Metadata = pageMetadata({
  title: 'How hiring works',
  description:
    'How a hire at Mimic Hire, a made-up company, goes: choosing, booking, picking up, returning and paying.',
  path: '/how-hiring-works',
});

export default function HowHiringWorksPage() {
  return (
    <article className="max-w-3xl">
      <h1 className="text-3xl font-bold">How hiring works</h1>
      <p className="mt-4">
        Mimic Hire is a made-up company in a practice project, so nothing here can be hired. This is
        how a hire would go, from choosing to the invoice.
      </p>

      <h2 className="mt-8 text-xl font-semibold">1. Choose what you need</h2>
      <p className="mt-2">
        <Link href="/equipment" className="underline hover:text-brand-600">
          Browse the equipment
        </Link>{' '}
        or search for it. A product shows the lowest day rate before tax. Choose a branch and your
        dates to see whether it is free and its price for those dates, with tax. If it is not free,
        we suggest other branches and nearby dates.
      </p>

      <h2 className="mt-8 text-xl font-semibold">2. Book it online</h2>
      <p className="mt-2">
        Sign in or{' '}
        <Link href="/account/register" className="underline hover:text-brand-600">
          create an account
        </Link>
        , and add what you need to your cart. Each item is held for you for 15 minutes while you
        decide. You place the order from your cart, and pay the deposit to confirm it (see{' '}
        <Link href="/deposits" className="underline hover:text-brand-600">
          deposits and cancelling
        </Link>
        ).
      </p>

      <h2 className="mt-8 text-xl font-semibold">3. Pick it up</h2>
      <p className="mt-2">
        Pick up at the branch you chose, on the date and at a time the branch is open. Opening hours
        and closures are on each{' '}
        <Link href="/branches" className="underline hover:text-brand-600">
          branch page
        </Link>
        , in the branch&apos;s own time. Staff check the order with you and hand the equipment over.
      </p>

      <h2 className="mt-8 text-xl font-semibold">4. Return it</h2>
      <p className="mt-2">
        Bring it back to the same branch when it is open. Staff check it in. The hire is priced from
        when you actually picked it up to when you actually return it, so a later return costs more.
        Anything extra, such as repairs for damage, is added to your order by the branch and shown
        there with its reason.
      </p>

      <h2 className="mt-8 text-xl font-semibold">5. Pay the balance and get your invoice</h2>
      <p className="mt-2">
        After the return, your order shows what is owed: the hire, any extra charges, less the
        deposit and anything you have paid at the branch. You pay the rest at the branch. When the
        order is closed you can open and print your invoice from your orders.
      </p>
    </article>
  );
}
