'use client';

import Link from 'next/link';
import { useRouter } from 'next/navigation';
import { useCallback, useEffect, useRef, useState } from 'react';
import { cancelShopOrder, getShopOrder, payShopOrderDeposit } from '@/api/endpoints';
import type { DepositResponse, ShopOrderResponse } from '@/api/model';
import { failureMessage, signInPath } from '@/lib/account';
import { ifMatch, newIdempotencyKey, problemDetail } from '@/lib/booking';
import { depositStatusText, isPageUrl, leaveFor } from '@/lib/deposits';
import {
  formatChargeable,
  formatLocal,
  formatMoney,
  formatRate,
  localPart,
  telHref,
} from '@/lib/format';
import { isOrderNumber, statusText } from '@/lib/orders';
import { FormMessage } from '../account/Field';
import { CreditNoteLinks } from './CreditNoteLinks';
import { DebitNoteLinks } from './DebitNoteLinks';

type Load =
  | { kind: 'loading' }
  | { kind: 'missing' }
  | { kind: 'failed'; reason: string }
  | { kind: 'order'; order: ShopOrderResponse };

/** A response's status, with 0 for none at all (apiFetch). */
type Answer = { status: number; data: unknown };

/** How often, and how many times, the page reads the order again while a payment is confirmed. */
export const confirmEvery = 2_000;
export const confirmTimes = 5;

/**
 * One of the customer's orders (M13): its status, branch, times, lines and totals, and the cancel
 * button while the rule allows it, or the reason it does not. Cancelling asks first, then sends
 * the order's version with a key, so a repeated click cancels once.
 *
 * From M14 an online order has a deposit, paid on the provider's page. Back from there
 * (`paid`), the page reads the order again a few times until the provider has confirmed it;
 * while it is unpaid and there is time, "Pay the deposit" goes to the provider's page again.
 */
export function OrderPanel({
  number,
  placed,
  paid = false,
}: {
  number: string;
  placed: boolean;
  paid?: boolean;
}) {
  const router = useRouter();
  const [load, setLoad] = useState<Load>(
    isOrderNumber(number) ? { kind: 'loading' } : { kind: 'missing' },
  );
  const [asking, setAsking] = useState(false);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<{ tone: 'error' | 'success'; text: string } | null>(null);
  const cancelling = useRef<string | null>(null);
  const question = useRef<HTMLDivElement>(null);
  const [now, setNow] = useState(() => Date.now());
  const [checks, setChecks] = useState(0);
  const path = `/account/orders/${number}`;

  const answered = useCallback(
    (response: Answer) => {
      if (response.status === 200) {
        setLoad({ kind: 'order', order: response.data as ShopOrderResponse });
      } else if (response.status === 404) {
        setLoad({ kind: 'missing' });
      } else if (response.status === 401) {
        router.replace(signInPath(path));
      } else {
        setLoad({
          kind: 'failed',
          reason:
            (response.status === 403 && problemDetail(response.data)) ||
            failureMessage(response.status),
        });
      }
    },
    [path, router],
  );

  useEffect(() => {
    if (!isOrderNumber(number)) {
      return;
    }

    let live = true;
    getShopOrder(number)
      .then((response: Answer) => live && answered(response))
      .catch(() => live && setLoad({ kind: 'failed', reason: failureMessage(0) }));
    return () => {
      live = false;
    };
  }, [answered, number]);

  useEffect(() => {
    if (asking) {
      question.current?.focus();
    }
  }, [asking]);

  useEffect(() => {
    const timer = setInterval(() => setNow(Date.now()), 15_000);
    return () => clearInterval(timer);
  }, []);

  // Back from the provider's page, the payment is confirmed when its event reaches the API.
  const confirming =
    paid && load.kind === 'order' && load.order.deposit?.status === 'Pending' && !message;
  useEffect(() => {
    if (!confirming || checks >= confirmTimes) {
      return;
    }

    const timer = setTimeout(() => {
      setChecks((n) => n + 1);
      getShopOrder(number)
        .then((response: Answer) => answered(response))
        .catch(() => undefined);
    }, confirmEvery);
    return () => clearTimeout(timer);
  }, [answered, checks, confirming, number]);

  async function payDeposit(order: ShopOrderResponse) {
    setBusy(true);
    setMessage(null);
    const response: Answer = await payShopOrderDeposit(order.number);
    if (response.status === 200) {
      const url = (response.data as DepositResponse).checkoutUrl;
      if (isPageUrl(url)) {
        leaveFor(url);
        return;
      }

      // Paid already: the provider is confirming it.
      answered(await getShopOrder(order.number));
      setBusy(false);
      return;
    }

    setBusy(false);
    if (response.status === 401) {
      router.replace(signInPath(path));
    } else if (response.status === 409) {
      answered(await getShopOrder(order.number));
      setMessage({
        tone: 'error',
        text: problemDetail(response.data) ?? 'This deposit cannot be paid now.',
      });
    } else if (response.status === 503) {
      setMessage({
        tone: 'error',
        text: 'The payment provider cannot be reached. Nothing has changed: try again in a few minutes.',
      });
    } else {
      setMessage({ tone: 'error', text: failureMessage(response.status) });
    }
  }

  async function cancel(order: ShopOrderResponse) {
    const key = cancelling.current ?? newIdempotencyKey();
    cancelling.current = key;
    setBusy(true);
    setMessage(null);
    const response: Answer = await cancelShopOrder(order.number, {
      headers: { ...ifMatch(order.version), 'Idempotency-Key': key },
    });
    setBusy(false);
    if (response.status !== 0) {
      cancelling.current = null;
    }

    if (response.status === 200) {
      setAsking(false);
      answered(response);
      setMessage({
        tone: 'success',
        text: 'Your order is cancelled. We have emailed you to say so.',
      });
    } else if (response.status === 409 || response.status === 412) {
      setAsking(false);
      answered(await getShopOrder(order.number));
      setMessage({
        tone: 'error',
        text:
          response.status === 409
            ? (problemDetail(response.data) ?? 'This order cannot be cancelled online.')
            : 'The order changed while you were looking at it. Check it, then try again.',
      });
    } else if (response.status === 0) {
      setMessage({
        tone: 'error',
        text: 'We could not tell whether the order was cancelled. Try again: it is only cancelled once.',
      });
    } else if (response.status === 401) {
      router.replace(signInPath(path));
    } else {
      setMessage({ tone: 'error', text: failureMessage(response.status) });
    }
  }

  if (load.kind === 'loading') {
    return <p aria-live="polite">Loading the order…</p>;
  }

  if (load.kind === 'missing') {
    return (
      <>
        <h1 className="mb-6 text-3xl font-bold">Order not found</h1>
        <p>
          We cannot find that order in your account.{' '}
          <Link href="/account/orders" className="font-semibold underline">
            See your orders
          </Link>
        </p>
      </>
    );
  }

  if (load.kind === 'failed') {
    return (
      <>
        <h1 className="mb-6 text-3xl font-bold">Order {number}</h1>
        <FormMessage tone="error">{load.reason}</FormMessage>
      </>
    );
  }

  const order = load.order;
  const branch = order.branch;
  const deposit = order.deposit;
  const payable =
    deposit !== null && deposit.status === 'Pending' && Date.parse(deposit.payBy) > now;
  return (
    <div className="flex flex-col gap-8">
      <div>
        <h1 className="text-3xl font-bold">Order {order.number}</h1>
        <p className="mt-1 text-lg">{statusText(order.status)}</p>
      </div>
      {placed && order.status === 'Reserved' && !message ? (
        <FormMessage tone="success">
          Your order is placed and the equipment is reserved for you. We have emailed you the
          details.
        </FormMessage>
      ) : null}
      {paid && deposit?.status === 'Paid' && !message ? (
        <FormMessage tone="success">
          Thank you: your deposit is paid, and the equipment is reserved for you.
        </FormMessage>
      ) : null}
      {message ? <FormMessage tone={message.tone}>{message.text}</FormMessage> : null}

      <section aria-labelledby="where-heading" className="flex flex-col gap-2">
        <h2 id="where-heading" className="text-xl font-semibold">
          Where and when
        </h2>
        <p>
          <strong>{branch.name}</strong>, {branch.addressLine}, {branch.city} {branch.postcode}.
          Phone{' '}
          <a href={telHref(branch.phone)} className="underline">
            {branch.phone}
          </a>
          .
        </p>
        <dl className="grid grid-cols-[auto_1fr] gap-x-6">
          <dt className="font-medium">Pickup</dt>
          <dd>{formatLocal(localPart(order.pickupAt))}</dd>
          <dt className="font-medium">Return</dt>
          <dd>{formatLocal(localPart(order.returnAt))}</dd>
        </dl>
      </section>

      <section aria-labelledby="lines-heading" className="flex flex-col gap-2">
        <h2 id="lines-heading" className="text-xl font-semibold">
          Equipment
        </h2>
        <table className="w-full text-left text-sm">
          <thead>
            <tr className="border-b">
              <th scope="col" className="py-2 pr-4">
                Item
              </th>
              <th scope="col" className="py-2 pr-4 text-right">
                How many
              </th>
              <th scope="col" className="py-2 pr-4">
                Charged for
              </th>
              <th scope="col" className="py-2 text-right">
                Price
              </th>
            </tr>
          </thead>
          <tbody>
            {order.lines.map((line) => (
              <tr key={line.product} className="border-b">
                <th scope="row" className="py-2 pr-4 font-medium">
                  {line.name}
                </th>
                <td className="py-2 pr-4 text-right">{line.quantity}</td>
                <td className="py-2 pr-4">
                  {formatChargeable(line.isHalfDay, line.chargeableDays)}
                </td>
                <td className="py-2 text-right">{formatMoney(line.net)}</td>
              </tr>
            ))}
          </tbody>
        </table>
        <dl className="mt-2 grid max-w-sm grid-cols-[1fr_auto] gap-x-6 gap-y-1">
          {Number(order.discount.amount) > 0 ? (
            <>
              <dt>List price</dt>
              <dd className="text-right">{formatMoney(order.gross)}</dd>
              <dt>Your discount ({order.discountPercent}%)</dt>
              <dd className="text-right">−{formatMoney(order.discount)}</dd>
            </>
          ) : null}
          <dt>Before tax</dt>
          <dd className="text-right">{formatMoney(order.subtotal)}</dd>
          <dt>Tax ({formatRate(order.taxRate)})</dt>
          <dd className="text-right">{formatMoney(order.tax)}</dd>
          {deposit ? (
            <>
              <dt className="font-semibold">Total</dt>
              <dd className="text-right font-semibold">{formatMoney(order.total)}</dd>
              <dt>Deposit, paid online</dt>
              <dd className="text-right">−{formatMoney(deposit.amount)}</dd>
              <dt className="font-semibold">Left to pay at the branch</dt>
              <dd className="text-right font-semibold">{formatMoney(deposit.payAtBranch)}</dd>
            </>
          ) : (
            <>
              <dt className="font-semibold">Total, paid at the branch</dt>
              <dd className="text-right font-semibold">{formatMoney(order.total)}</dd>
            </>
          )}
        </dl>
      </section>

      {deposit ? (
        <section aria-labelledby="deposit-heading" className="flex flex-col gap-3">
          <h2 id="deposit-heading" className="text-xl font-semibold">
            Deposit
          </h2>
          <dl className="grid grid-cols-[auto_1fr] gap-x-6">
            <dt className="font-medium">Amount</dt>
            <dd>{formatMoney(deposit.amount)}</dd>
            <dt className="font-medium">Status</dt>
            <dd>{depositStatusText(deposit.status)}</dd>
            {deposit.paidAt ? (
              <>
                <dt className="font-medium">Paid</dt>
                <dd>{formatLocal(localPart(deposit.paidAt))}</dd>
              </>
            ) : null}
            {deposit.refundedAt ? (
              <>
                <dt className="font-medium">Refunded</dt>
                <dd>{formatLocal(localPart(deposit.refundedAt))}</dd>
              </>
            ) : null}
          </dl>
          {confirming ? (
            <p aria-live="polite">
              {checks < confirmTimes
                ? 'We are confirming your payment with the payment provider…'
                : 'Your payment is still being confirmed. Reload this page in a minute to see it.'}
            </p>
          ) : payable ? (
            <>
              <p>
                To keep this order, pay the deposit by {formatLocal(localPart(deposit.payBy))}. If
                it is not paid by then, the order is cancelled and the equipment goes back for
                others to hire.
              </p>
              <button
                type="button"
                onClick={() => payDeposit(order)}
                disabled={busy}
                className="self-start rounded bg-brand-700 px-4 py-2 text-sm font-semibold text-white hover:bg-brand-600 disabled:opacity-60"
              >
                Pay the deposit
              </button>
            </>
          ) : null}
        </section>
      ) : null}

      {order.settlement ? (
        <section aria-labelledby="settlement-heading" className="flex flex-col gap-3">
          <h2 id="settlement-heading" className="text-xl font-semibold">
            What it came to
          </h2>
          {order.settlement.charges.length > 0 ? (
            <table className="w-full text-left text-sm">
              <thead>
                <tr className="border-b">
                  <th scope="col" className="py-2 pr-4">
                    Charge
                  </th>
                  <th scope="col" className="py-2 text-right">
                    With tax
                  </th>
                </tr>
              </thead>
              <tbody>
                {order.settlement.charges.map((charge) => (
                  <tr key={`${charge.type}-${charge.description}`} className="border-b">
                    <th scope="row" className="py-2 pr-4 font-medium">
                      {charge.description}
                    </th>
                    <td className="py-2 text-right">{formatMoney(charge.total)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          ) : null}
          <dl className="grid max-w-sm grid-cols-[1fr_auto] gap-x-6 gap-y-1">
            <dt>Hire</dt>
            <dd className="text-right">{formatMoney(order.total)}</dd>
            <dt>Charges</dt>
            <dd className="text-right">{formatMoney(order.settlement.chargesTotal)}</dd>
            {Number(order.settlement.debited.amount) > 0 ? (
              <>
                <dt>Added later</dt>
                <dd className="text-right">{formatMoney(order.settlement.debited)}</dd>
              </>
            ) : null}
            {Number(order.settlement.credited.amount) > 0 ? (
              <>
                <dt>Credited</dt>
                <dd className="text-right">−{formatMoney(order.settlement.credited)}</dd>
              </>
            ) : null}
            {Number(order.settlement.writtenOff.amount) > 0 ? (
              <>
                <dt>Written off</dt>
                <dd className="text-right">−{formatMoney(order.settlement.writtenOff)}</dd>
              </>
            ) : null}
            {Number(order.settlement.depositPaid.amount) > 0 ? (
              <>
                <dt>Deposit paid online</dt>
                <dd className="text-right">−{formatMoney(order.settlement.depositPaid)}</dd>
              </>
            ) : null}
            {Number(order.settlement.paidAtBranch.amount) > 0 ? (
              <>
                <dt>Paid at the branch</dt>
                <dd className="text-right">−{formatMoney(order.settlement.paidAtBranch)}</dd>
              </>
            ) : null}
            {Number(order.settlement.refundedAtBranch.amount) > 0 ? (
              <>
                <dt>Refunded</dt>
                <dd className="text-right">{formatMoney(order.settlement.refundedAtBranch)}</dd>
              </>
            ) : null}
            <dt className="font-semibold">
              {Number(order.settlement.balance.amount) > 0
                ? 'Still to pay'
                : Number(order.settlement.balance.amount) < 0
                  ? 'We owe you'
                  : 'Balance'}
            </dt>
            <dd className="text-right font-semibold">
              {Number(order.settlement.balance.amount) === 0
                ? 'Nothing owing'
                : formatMoney({
                    amount: order.settlement.balance.amount.replace('-', ''),
                    currency: order.settlement.balance.currency,
                  })}
            </dd>
          </dl>
          {order.settlement.invoiceNumber ? (
            <p>
              <Link href={`/account/orders/${order.number}/invoice`} className="underline">
                Invoice {order.settlement.invoiceNumber}
              </Link>
            </p>
          ) : null}
          {order.settlement.invoiceNumber ? (
            <>
              <CreditNoteLinks number={order.number} />
              <DebitNoteLinks number={order.number} />
            </>
          ) : null}
        </section>
      ) : null}

      {order.status !== 'Cancelled' ? (
        <section aria-labelledby="cancel-heading" className="flex flex-col gap-3">
          <h2 id="cancel-heading" className="text-xl font-semibold">
            Cancelling
          </h2>
          {order.canCancel && order.cancelUntil ? (
            <>
              <p>
                You can cancel this order online until {formatLocal(localPart(order.cancelUntil))},
                24 hours before the pickup.
              </p>
              {asking ? (
                <div
                  ref={question}
                  tabIndex={-1}
                  role="group"
                  aria-labelledby="cancel-question"
                  className="flex flex-col gap-3 rounded border border-amber-300 bg-amber-50 p-4"
                >
                  <p id="cancel-question" className="font-semibold">
                    Cancel order {order.number}? The equipment goes back for others to hire.
                  </p>
                  <div className="flex flex-wrap gap-3">
                    <button
                      type="button"
                      onClick={() => cancel(order)}
                      disabled={busy}
                      className="rounded bg-red-700 px-4 py-2 text-sm font-semibold text-white hover:bg-red-600 disabled:opacity-60"
                    >
                      Yes, cancel it
                    </button>
                    <button
                      type="button"
                      onClick={() => setAsking(false)}
                      className="rounded border px-4 py-2 text-sm"
                    >
                      Keep my order
                    </button>
                  </div>
                </div>
              ) : (
                <button
                  type="button"
                  onClick={() => setAsking(true)}
                  className="self-start rounded border border-red-700 px-4 py-2 text-sm font-semibold text-red-800"
                >
                  Cancel this order
                </button>
              )}
            </>
          ) : (
            <p>
              {order.cancelReason ?? 'This order cannot be cancelled online.'} Phone{' '}
              <a href={telHref(branch.phone)} className="underline">
                {branch.phone}
              </a>
              .
            </p>
          )}
        </section>
      ) : null}

      <p>
        <Link href="/account/orders" className="underline">
          All your orders
        </Link>
      </p>
    </div>
  );
}
