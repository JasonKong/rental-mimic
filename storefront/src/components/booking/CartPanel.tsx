'use client';

import Image from 'next/image';
import Link from 'next/link';
import { useRouter } from 'next/navigation';
import { type FormEvent, useCallback, useEffect, useRef, useState } from 'react';
import {
  getShopCart,
  holdShopCart,
  placeShopOrder,
  removeShopCartLine,
  updateShopCartLine,
} from '@/api/endpoints';
import type {
  CartLineResponse,
  CartResponse,
  Money,
  PublicBranchSummary,
  ShopOrderResponse,
} from '@/api/model';
import { failureMessage, fieldErrorsOf, signInPath } from '@/lib/account';
import {
  ifMatch,
  minutesLeft,
  newIdempotencyKey,
  problemDetail,
  problemProduct,
  problemTotal,
} from '@/lib/booking';
import { isPageUrl, leaveFor } from '@/lib/deposits';
import {
  formatChargeable,
  formatLocal,
  formatMoney,
  formatRate,
  formatTime,
  localPart,
} from '@/lib/format';
import { FormMessage } from '../account/Field';
import { CartPeriodForm } from './CartPeriodForm';

type Load =
  | { kind: 'loading' }
  | { kind: 'cannotBook'; reason: string }
  | { kind: 'failed'; reason: string }
  | { kind: 'cart'; cart: CartResponse };

type Message = { tone: 'error' | 'success'; text: string };

/** A response's status, with 0 for none at all (apiFetch). */
type Answer = { status: number; data: unknown };

/**
 * The signed-in customer's cart (M13): where and when, each line with its price and how long its
 * units are held, changing a quantity, removing a line, holding expired lines again, and the
 * review that places the order. The order is placed with the cart's version and the total the
 * customer saw; a changed price shows the new total to accept, and a lost answer is sent again
 * with the same key, so it never makes a second order.
 */
export function CartPanel({ branches }: { branches: PublicBranchSummary[] }) {
  const router = useRouter();
  const [load, setLoad] = useState<Load>({ kind: 'loading' });
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<Message | null>(null);
  const [lineErrors, setLineErrors] = useState<Record<string, string[]>>({});
  const [accepted, setAccepted] = useState<Money | null>(null);
  const [now, setNow] = useState(() => Date.now());
  const placing = useRef<string | null>(null);
  const linesHeading = useRef<HTMLHeadingElement>(null);

  const answered = useCallback(
    (response: Answer): CartResponse | null => {
      if (response.status === 200) {
        const cart = response.data as CartResponse;
        setLoad({ kind: 'cart', cart });
        return cart;
      }

      if (response.status === 401) {
        router.replace(signInPath('/cart'));
      } else if (response.status === 403) {
        setLoad({
          kind: 'cannotBook',
          reason: problemDetail(response.data) ?? 'Your account cannot book online.',
        });
      }

      return null;
    },
    [router],
  );

  const reload = useCallback(async () => {
    const response: Answer = await getShopCart();
    if (!answered(response) && response.status !== 401 && response.status !== 403) {
      setLoad({ kind: 'failed', reason: failureMessage(response.status) });
    }
  }, [answered]);

  useEffect(() => {
    let live = true;
    getShopCart()
      .then((response: Answer) => {
        if (live && !answered(response) && response.status !== 401 && response.status !== 403) {
          setLoad({ kind: 'failed', reason: failureMessage(response.status) });
        }
      })
      .catch(() => live && setLoad({ kind: 'failed', reason: failureMessage(0) }));
    return () => {
      live = false;
    };
  }, [answered]);

  // Each hold's time left, a little after each minute.
  useEffect(() => {
    const timer = setInterval(() => setNow(Date.now()), 15_000);
    return () => clearInterval(timer);
  }, []);

  /** Runs one change of the cart: the answer is the cart, or a problem said here. */
  async function change(run: () => Promise<Answer>, line?: string) {
    setBusy(true);
    setMessage(null);
    const response = await run();
    setBusy(false);
    if (line) {
      setLineErrors((errors) => ({
        ...errors,
        [line]: fieldErrorsOf(response.data).quantity ?? [],
      }));
    }

    const cart = answered(response);
    if (cart) {
      setAccepted(null);
      return cart;
    }

    if (response.status === 409) {
      setMessage({
        tone: 'error',
        text: problemDetail(response.data) ?? 'Not enough are free for these dates.',
      });
    } else if (response.status === 400 && !line) {
      setMessage({
        tone: 'error',
        text:
          Object.values(fieldErrorsOf(response.data)).flat()[0] ??
          'Something in the cart needs changing first.',
      });
    } else if (response.status !== 400 && response.status !== 401 && response.status !== 403) {
      setMessage({ tone: 'error', text: failureMessage(response.status) });
    }

    return null;
  }

  async function updateLine(event: FormEvent<HTMLFormElement>, line: CartLineResponse) {
    event.preventDefault();
    const quantity = Number(new FormData(event.currentTarget).get('quantity'));
    await change(() => updateShopCartLine(line.product, { quantity }), line.product);
  }

  async function removeLine(line: CartLineResponse) {
    const cart = await change(() => removeShopCartLine(line.product));
    if (cart) {
      setMessage({ tone: 'success', text: `${line.name} is out of your cart.` });
      linesHeading.current?.focus();
    }
  }

  async function holdAgain() {
    const cart = await change(() => holdShopCart());
    if (cart) {
      const notHeld = cart.lines.filter((l) => !l.held).map((l) => l.name);
      setMessage(
        notHeld.length === 0
          ? { tone: 'success', text: 'Everything in your cart is held again.' }
          : {
              tone: 'error',
              text: `Not enough are free any more of: ${notHeld.join(', ')}. Change how many, remove it, or choose other dates.`,
            },
      );
    }
  }

  async function place(cart: CartResponse) {
    if (!cart.version || !cart.price) {
      return;
    }

    const total = accepted ?? cart.price.total;
    // A request that got no answer is sent again with its key: the API answers it once.
    const key = placing.current ?? newIdempotencyKey();
    placing.current = key;
    setBusy(true);
    setMessage(null);
    const response: Answer = await placeShopOrder(
      { expectedTotal: total.amount },
      { headers: { ...ifMatch(cart.version), 'Idempotency-Key': key } },
    );
    if (response.status !== 0) {
      placing.current = null;
    }

    if (response.status === 201) {
      const order = response.data as ShopOrderResponse;
      // The deposit is paid on the provider's page (M14); without one, the order's page offers it.
      const checkout = order.deposit?.checkoutUrl;
      if (isPageUrl(checkout)) {
        leaveFor(checkout);
        return;
      }

      router.push(`/account/orders/${encodeURIComponent(order.number)}?placed=1`);
      return;
    }

    setBusy(false);
    const code = (response.data as { code?: string } | undefined)?.code;
    if (code === 'PRICE_CHANGED') {
      const newTotal = problemTotal(response.data);
      await reload();
      setAccepted(newTotal ?? null);
      setMessage({
        tone: 'error',
        text: newTotal
          ? `The total is now ${formatMoney(newTotal)}, not ${formatMoney(total)}. Check the prices, then place the order at the new total.`
          : 'The prices have changed. Check them, then place the order again.',
      });
    } else if (code === 'NOT_AVAILABLE') {
      const name = cart.lines.find((l) => l.product === problemProduct(response.data))?.name;
      await reload();
      setMessage({
        tone: 'error',
        text: `${name ?? 'Something in your cart'} is no longer free for these dates. Change how many, remove it, or choose other dates.`,
      });
    } else if (response.status === 409 || response.status === 412) {
      await reload();
      setMessage({
        tone: 'error',
        text: 'Your cart changed in another window. Check it, then place the order again.',
      });
    } else if (response.status === 0) {
      setMessage({
        tone: 'error',
        text: 'We could not tell whether your order went through. Try again: it will not be placed twice.',
      });
    } else if (response.status === 401) {
      router.replace(signInPath('/cart'));
    } else if (response.status === 400 || response.status === 422) {
      setMessage({
        tone: 'error',
        text:
          problemDetail(response.data) ??
          Object.values(fieldErrorsOf(response.data)).flat()[0] ??
          failureMessage(response.status),
      });
    } else {
      setMessage({ tone: 'error', text: failureMessage(response.status) });
    }
  }

  if (load.kind === 'loading') {
    return <p aria-live="polite">Loading your cart…</p>;
  }

  if (load.kind !== 'cart') {
    return <FormMessage tone="error">{load.reason}</FormMessage>;
  }

  const cart = load.cart;
  if (cart.lines.length === 0 || !cart.branch || !cart.pickupAt || !cart.returnAt) {
    return (
      <div className="flex flex-col gap-4">
        {message ? <FormMessage tone={message.tone}>{message.text}</FormMessage> : null}
        <p>Your cart is empty.</p>
        <p>
          <Link href="/equipment" className="font-semibold underline">
            Find equipment to hire
          </Link>
        </p>
      </div>
    );
  }

  const expired = cart.lines.filter((line) => !isHeld(line, now));
  const total = accepted ?? cart.price?.total ?? null;
  return (
    <div className="flex flex-col gap-10">
      <section aria-labelledby="when-heading" className="flex flex-col gap-3">
        <h2 id="when-heading" className="text-xl font-semibold">
          Where and when
        </h2>
        <p>
          Pick up at <strong>{cart.branch.name}</strong> on {formatLocal(localPart(cart.pickupAt))},
          and return by {formatLocal(localPart(cart.returnAt))}.
        </p>
        <details>
          <summary className="cursor-pointer text-sm font-medium">
            Change the branch or the dates
          </summary>
          <CartPeriodForm
            cart={cart}
            branches={branches}
            onChanged={(changed) => {
              setLoad({ kind: 'cart', cart: changed });
              setAccepted(null);
              setMessage({ tone: 'success', text: 'Your whole cart moved to the new dates.' });
            }}
            onStale={reload}
          />
        </details>
      </section>

      <section aria-labelledby="lines-heading" className="flex flex-col gap-4">
        <h2 id="lines-heading" ref={linesHeading} tabIndex={-1} className="text-xl font-semibold">
          In your cart
        </h2>
        {message ? <FormMessage tone={message.tone}>{message.text}</FormMessage> : null}
        {expired.length > 0 ? (
          <div className="flex flex-wrap items-center gap-3 rounded border border-amber-300 bg-amber-50 p-3 text-sm">
            <p>
              {expired.length === 1 ? 'One line is' : `${expired.length} lines are`} no longer held
              for you. Hold them again to keep the units while you finish.
            </p>
            <button
              type="button"
              onClick={holdAgain}
              disabled={busy}
              className="rounded border border-brand-700 px-3 py-1 font-semibold disabled:opacity-60"
            >
              Hold again
            </button>
          </div>
        ) : null}
        <ul className="flex flex-col gap-4">
          {cart.lines.map((line) => (
            <li key={line.product} className="flex flex-wrap gap-4 rounded border p-4">
              {line.image ? (
                <Image
                  unoptimized
                  src={line.image.url}
                  alt=""
                  width={line.image.width}
                  height={line.image.height}
                  className="h-20 w-28 rounded object-cover"
                />
              ) : null}
              <div className="flex min-w-60 flex-1 flex-col gap-2">
                <h3 className="font-semibold">{line.name}</h3>
                <p className="text-sm">{holdText(line, now)}</p>
                {line.price ? (
                  <p className="text-sm">
                    {formatMoney(line.price.net)} for {line.quantity}, charged for{' '}
                    {formatChargeable(line.price.isHalfDay, line.price.chargeableDays)}
                    {Number(line.price.discount.amount) > 0
                      ? ` (list price ${formatMoney(line.price.gross)}, less ${formatMoney(line.price.discount)})`
                      : null}
                    .
                  </p>
                ) : (
                  <p className="text-sm">No online price at this branch. Call the branch.</p>
                )}
                <form
                  onSubmit={(event) => updateLine(event, line)}
                  noValidate
                  className="flex flex-wrap items-end gap-3"
                >
                  <div className="flex flex-col gap-1">
                    <label htmlFor={`quantity-${line.product}`} className="text-sm font-medium">
                      How many {line.name}
                    </label>
                    <input
                      id={`quantity-${line.product}`}
                      name="quantity"
                      type="number"
                      inputMode="numeric"
                      min={1}
                      max={20}
                      defaultValue={line.quantity}
                      key={`${line.product}-${line.quantity}`}
                      aria-invalid={lineErrors[line.product]?.length ? true : undefined}
                      aria-describedby={
                        lineErrors[line.product]?.length
                          ? `quantity-${line.product}-errors`
                          : undefined
                      }
                      className="w-24 rounded border border-brand-700/40 px-3 py-2 aria-invalid:border-red-600"
                    />
                  </div>
                  <button
                    type="submit"
                    disabled={busy}
                    className="rounded border border-brand-700 px-3 py-2 text-sm font-semibold disabled:opacity-60"
                  >
                    Update
                  </button>
                  <button
                    type="button"
                    onClick={() => removeLine(line)}
                    disabled={busy}
                    aria-label={`Remove ${line.name}`}
                    className="rounded px-3 py-2 text-sm underline disabled:opacity-60"
                  >
                    Remove
                  </button>
                </form>
                {lineErrors[line.product]?.length ? (
                  <ul id={`quantity-${line.product}-errors`} className="text-sm text-red-700">
                    {lineErrors[line.product]!.map((error) => (
                      <li key={error}>{error}</li>
                    ))}
                  </ul>
                ) : null}
              </div>
            </li>
          ))}
        </ul>
      </section>

      <section aria-labelledby="review-heading" className="flex flex-col gap-4">
        <h2 id="review-heading" className="text-xl font-semibold">
          Review and place your order
        </h2>
        {cart.price ? (
          <dl className="grid max-w-sm grid-cols-[1fr_auto] gap-x-6 gap-y-1">
            {Number(cart.price.discount.amount) > 0 ? (
              <>
                <dt>List price</dt>
                <dd className="text-right">{formatMoney(cart.price.gross)}</dd>
                <dt>Your discount ({cart.price.discountPercent}%)</dt>
                <dd className="text-right">−{formatMoney(cart.price.discount)}</dd>
              </>
            ) : null}
            <dt>Before tax</dt>
            <dd className="text-right">{formatMoney(cart.price.subtotal)}</dd>
            <dt>Tax ({formatRate(cart.price.taxRate)})</dt>
            <dd className="text-right">{formatMoney(cart.price.tax)}</dd>
            <dt className="font-semibold">Total</dt>
            <dd className="text-right font-semibold">{formatMoney(cart.price.total)}</dd>
          </dl>
        ) : (
          <p>
            Something in your cart has no online price at {cart.branch.name}. Remove it, or call the
            branch to book it.
          </p>
        )}
        {total ? (
          <>
            <p className="text-sm">
              You pay {formatMoney(total)} at {cart.branch.name} when you pick up. Nothing is
              charged online. You can cancel online until 24 hours before the pickup.
            </p>
            <button
              type="button"
              onClick={() => place(cart)}
              disabled={busy}
              className="self-start rounded bg-brand-700 px-4 py-2 font-semibold text-white hover:bg-brand-600 disabled:opacity-60"
            >
              {accepted ? `Place my order at ${formatMoney(accepted)}` : 'Place my order'}
            </button>
          </>
        ) : null}
      </section>
    </div>
  );
}

/** Whether a line's units are held now, by the browser's clock. */
function isHeld(line: CartLineResponse, now: number): boolean {
  return line.held && line.heldUntil !== null && minutesLeft(line.heldUntil, now) > 0;
}

function holdText(line: CartLineResponse, now: number): string {
  if (!isHeld(line, now) || !line.heldUntil) {
    return 'No longer held: the units may go to someone else.';
  }

  const left = minutesLeft(line.heldUntil, now);
  return `Held for you until ${formatTime(localPart(line.heldUntil).slice(11))} (${left} min left).`;
}
