'use client';

import Link from 'next/link';
import { useRouter } from 'next/navigation';
import { useEffect, useState } from 'react';
import { getFakeCheckout, payFakeCheckout } from '@/api/endpoints';
import type { FakeCheckoutResponse } from '@/api/model';
import { failureMessage, signInPath } from '@/lib/account';
import { problemDetail } from '@/lib/booking';
import { isPageUrl, isSessionId, leaveFor } from '@/lib/deposits';
import { formatMoney } from '@/lib/format';
import { FormMessage } from '../account/Field';

type Load =
  | { kind: 'loading' }
  | { kind: 'missing' }
  | { kind: 'failed'; reason: string }
  | { kind: 'session'; session: FakeCheckoutResponse };

/** A response's status, with 0 for none at all (apiFetch). */
type Answer = { status: number; data: unknown };

/**
 * The fake provider's checkout (M14). It says plainly that it is a test page: no card is asked
 * for and no money moves. "Pay" pays the session and goes back to the order, as the provider's
 * page would; "Cancel" goes back without paying.
 */
export function FakeCheckoutPanel({ session }: { session: string }) {
  const router = useRouter();
  const [load, setLoad] = useState<Load>(
    isSessionId(session) ? { kind: 'loading' } : { kind: 'missing' },
  );
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<string | null>(null);
  const path = `/fake-checkout/${session}`;

  useEffect(() => {
    if (!isSessionId(session)) {
      return;
    }

    let live = true;
    getFakeCheckout(session)
      .then((response: Answer) => {
        if (!live) {
          return;
        }

        if (response.status === 200) {
          setLoad({ kind: 'session', session: response.data as FakeCheckoutResponse });
        } else if (response.status === 404) {
          setLoad({ kind: 'missing' });
        } else if (response.status === 401) {
          router.replace(signInPath(path));
        } else {
          setLoad({ kind: 'failed', reason: failureMessage(response.status) });
        }
      })
      .catch(() => live && setLoad({ kind: 'failed', reason: failureMessage(0) }));
    return () => {
      live = false;
    };
  }, [path, router, session]);

  async function pay(current: FakeCheckoutResponse) {
    setBusy(true);
    setMessage(null);
    const response: Answer = await payFakeCheckout(current.session);
    if (response.status === 200) {
      const paid = response.data as FakeCheckoutResponse;
      if (isPageUrl(paid.successUrl)) {
        leaveFor(paid.successUrl);
        return;
      }
    }

    setBusy(false);
    if (response.status === 409) {
      setMessage(problemDetail(response.data) ?? 'This checkout is closed.');
    } else if (response.status === 401) {
      router.replace(signInPath(path));
    } else {
      setMessage(failureMessage(response.status));
    }
  }

  const notice = (
    <p className="rounded border-2 border-dashed border-amber-500 bg-amber-50 px-4 py-3 font-semibold text-amber-900">
      Test payment page. This is the demo&apos;s fake payment provider: no card is asked for and no
      money moves.
    </p>
  );

  if (load.kind === 'loading') {
    return <p aria-live="polite">Loading the payment…</p>;
  }

  if (load.kind !== 'session') {
    return (
      <div className="flex flex-col gap-6">
        <h1 className="text-3xl font-bold">Test payment</h1>
        {notice}
        {load.kind === 'failed' ? (
          <FormMessage tone="error">{load.reason}</FormMessage>
        ) : (
          <p>
            We cannot find that payment.{' '}
            <Link href="/account/orders" className="font-semibold underline">
              See your orders
            </Link>
          </p>
        )}
      </div>
    );
  }

  const current = load.session;
  return (
    <div className="flex flex-col gap-6">
      <h1 className="text-3xl font-bold">Test payment</h1>
      {notice}
      {message ? <FormMessage tone="error">{message}</FormMessage> : null}
      <dl className="grid grid-cols-[auto_1fr] gap-x-6 gap-y-1">
        <dt className="font-medium">For</dt>
        <dd>{current.description}</dd>
        <dt className="font-medium">Amount</dt>
        <dd className="font-semibold">{formatMoney(current.amount)}</dd>
      </dl>
      {current.state === 'Open' ? (
        <div className="flex flex-wrap items-center gap-4">
          <button
            type="button"
            onClick={() => pay(current)}
            disabled={busy}
            className="rounded bg-brand-700 px-4 py-2 font-semibold text-white hover:bg-brand-600 disabled:opacity-60"
          >
            Pay {formatMoney(current.amount)}
          </button>
          {isPageUrl(current.cancelUrl) ? (
            <a href={current.cancelUrl} className="underline">
              Cancel and go back
            </a>
          ) : null}
        </div>
      ) : (
        <p>
          {current.state === 'Complete' ? 'This payment is made.' : 'This payment has expired.'}{' '}
          {isPageUrl(current.cancelUrl) ? (
            <a href={current.cancelUrl} className="font-semibold underline">
              Back to your order
            </a>
          ) : null}
        </p>
      )}
    </div>
  );
}
