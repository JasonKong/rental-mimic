'use client';

import Link from 'next/link';
import { type ChangeEvent, type FormEvent, useCallback, useEffect, useRef, useState } from 'react';
import {
  addShopCartLine,
  getPublicAvailability,
  getPublicBranch,
  getShopCart,
  setShopCart,
} from '@/api/endpoints';
import type {
  CartResponse,
  PublicAvailability,
  PublicBranch,
  PublicBranchSummary,
} from '@/api/model';
import { failureMessage, type FieldErrors, fieldErrorsOf, signInPath } from '@/lib/account';
import {
  bandText,
  type BookingChoice,
  choicePath,
  hoursOn,
  hoursText,
  ifMatch,
  joinLocal,
  problemDetail,
  problemProduct,
  readChoice,
} from '@/lib/booking';
import {
  formatChargeable,
  formatLocal,
  formatMoney,
  formatRate,
  formatTime,
  localPart,
  weekDays,
} from '@/lib/format';
import { Field, FormMessage } from '../account/Field';
import { Alternatives } from './Alternatives';

/** Who is looking, as the cart answers it: a customer who can book has a cart, maybe empty. */
type Session =
  | { kind: 'loading' }
  | { kind: 'signedOut' }
  | { kind: 'cannotBook'; reason: string }
  | { kind: 'unknown'; reason: string }
  | { kind: 'signedIn'; cart: CartResponse };

/** The availability answer for one choice, kept with the choice it answers. */
interface Answer {
  key: string;
  result?: PublicAvailability;
  errors: FieldErrors;
  failure?: string;
}

type Outcome = { tone: 'error'; text: string } | { tone: 'added'; heldUntil: string | null };

interface BookingPanelProps {
  product: { slug: string; name: string };
  branches: PublicBranchSummary[];
  /** The product page's own address, to come back to after signing in. */
  path: string;
}

/**
 * The booking panel on a product page (M13), a client component: the branch, the pickup and the
 * return with the branch's hours, and the quantity. It reads the availability band and the list
 * price from the browser, so the product page, which is cached, stays the same for every visitor.
 * A signed-in customer adds to their cart; a cart that already has a branch and a period sets the
 * panel's, and choosing others changes the whole cart once the customer confirms it.
 */
export function BookingPanel({ product, branches, path }: BookingPanelProps) {
  const [session, setSession] = useState<Session>({ kind: 'loading' });
  const [branch, setBranch] = useState('');
  const [pickupDate, setPickupDate] = useState('');
  const [pickupTime, setPickupTime] = useState('');
  const [returnDate, setReturnDate] = useState('');
  const [returnTime, setReturnTime] = useState('');
  const [quantity, setQuantity] = useState('1');
  const [details, setDetails] = useState<Record<string, PublicBranch>>({});
  const [answer, setAnswer] = useState<Answer | null>(null);
  const [addErrors, setAddErrors] = useState<FieldErrors>({});
  const [outcome, setOutcome] = useState<Outcome | null>(null);
  const [confirming, setConfirming] = useState(false);
  const [busy, setBusy] = useState(false);
  const touched = useRef(false);
  const confirmation = useRef<HTMLDivElement>(null);

  const from = joinLocal(pickupDate, pickupTime);
  const to = joinLocal(returnDate, returnTime);
  const count = Number(quantity);
  const choice: BookingChoice | null =
    branch && from && to && Number.isInteger(count) && count >= 1 && count <= 20
      ? { branch, from, to, quantity: count }
      : null;
  const key = choice ? `${choice.branch}|${choice.from}|${choice.to}|${choice.quantity}` : null;
  const current = answer && answer.key === key ? answer : null;
  const branchDetails = branch ? details[branch] : undefined;

  const choose = useCallback((next: Partial<BookingChoice>) => {
    if (next.branch) {
      setBranch(next.branch);
    }

    if (next.from) {
      setPickupDate(next.from.slice(0, 10));
      setPickupTime(next.from.slice(11, 16));
    }

    if (next.to) {
      setReturnDate(next.to.slice(0, 10));
      setReturnTime(next.to.slice(11, 16));
    }

    if (next.quantity) {
      setQuantity(String(next.quantity));
    }
  }, []);

  // Who is looking, and their cart. The address's choice, kept while they signed in, comes
  // first; otherwise the cart's branch and period, unless the visitor has started choosing.
  useEffect(() => {
    let live = true;
    const fromAddress = readChoice(window.location.search);
    getShopCart()
      .then((response) => {
        if (!live) {
          return;
        }

        const status: number = response.status;
        if (!touched.current) {
          choose(fromAddress);
        }

        if (response.status === 200) {
          const cart = response.data;
          setSession({ kind: 'signedIn', cart });
          if (
            !touched.current &&
            !fromAddress.branch &&
            cart.branch &&
            cart.pickupAt &&
            cart.returnAt
          ) {
            choose({
              branch: cart.branch.slug,
              from: localPart(cart.pickupAt),
              to: localPart(cart.returnAt),
            });
          }
        } else if (status === 401) {
          setSession({ kind: 'signedOut' });
        } else if (status === 403) {
          setSession({
            kind: 'cannotBook',
            reason: problemDetail(response.data) ?? 'Your account cannot book online.',
          });
        } else {
          setSession({ kind: 'unknown', reason: failureMessage(status) });
        }
      })
      .catch(() => live && setSession({ kind: 'unknown', reason: failureMessage(0) }));
    return () => {
      live = false;
    };
  }, [choose]);

  // The chosen branch's hours and closures, read once each.
  useEffect(() => {
    if (!branch || details[branch]) {
      return;
    }

    let live = true;
    getPublicBranch(branch)
      .then((response) => {
        if (live && response.status === 200) {
          setDetails((known) => ({ ...known, [branch]: response.data }));
        }
      })
      .catch(() => undefined);
    return () => {
      live = false;
    };
  }, [branch, details]);

  // The band and the list price for a whole choice, a moment after the last change.
  useEffect(() => {
    if (!choice || !key) {
      return;
    }

    let live = true;
    const timer = setTimeout(() => {
      getPublicAvailability({ ...choice, product: product.slug })
        .then((response) => {
          if (!live) {
            return;
          }

          const status: number = response.status;
          if (response.status === 200) {
            setAnswer({ key, result: response.data, errors: {} });
          } else if (status === 400) {
            setAnswer({ key, errors: fieldErrorsOf(response.data) });
          } else {
            setAnswer({ key, errors: {}, failure: failureMessage(status) });
          }
        })
        .catch(() => live && setAnswer({ key, errors: {}, failure: failureMessage(0) }));
    }, 250);
    return () => {
      live = false;
      clearTimeout(timer);
    };
    // The choice is new on each render; its key says when it changed.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [key, product.slug]);

  useEffect(() => {
    if (confirming) {
      confirmation.current?.focus();
    }
  }, [confirming]);

  function edit(set: (value: string) => void) {
    return (event: ChangeEvent<HTMLInputElement | HTMLSelectElement>) => {
      touched.current = true;
      setOutcome(null);
      setConfirming(false);
      set(event.target.value);
    };
  }

  /** A date picked with no time yet takes the branch's opening (pickup) or closing (return) time. */
  function pickDate(
    setDate: (value: string) => void,
    time: string,
    setTime: (value: string) => void,
    end: 'opensAt' | 'closesAt',
  ) {
    return (event: ChangeEvent<HTMLInputElement>) => {
      edit(setDate)(event);
      const date = event.target.value;
      if (!time && date && branchDetails) {
        const hours = hoursOn(branchDetails, date);
        if (!('closed' in hours)) {
          setTime(hours[end]);
        }
      }
    };
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (session.kind !== 'signedIn' || busy) {
      return;
    }

    if (!choice) {
      setOutcome({
        tone: 'error',
        text: 'Choose a branch, a pickup, a return and how many first.',
      });
      return;
    }

    const cart = session.cart;
    if (cart.lines.length > 0 && !sameAsCart(cart, choice)) {
      setConfirming(true);
      return;
    }

    setBusy(true);
    await addLine(choice);
    setBusy(false);
  }

  async function changeCartAndAdd() {
    const cart = session.kind === 'signedIn' ? session.cart : null;
    if (!cart?.version || !choice) {
      return;
    }

    setBusy(true);
    setOutcome(null);
    const response = await setShopCart(
      { branch: choice.branch, pickupAt: choice.from, returnAt: choice.to },
      { headers: ifMatch(cart.version) },
    );
    const status: number = response.status;
    if (response.status === 200) {
      setSession({ kind: 'signedIn', cart: response.data });
      setConfirming(false);
      await addLine(choice);
    } else if (status === 409) {
      const slug = problemProduct(response.data);
      const name =
        cart.lines.find((line) => line.product === slug)?.name ?? 'A product in your cart';
      setConfirming(false);
      setOutcome({
        tone: 'error',
        text: `${name} cannot be held for the new branch and dates, so your cart has not changed.`,
      });
    } else if (status === 412) {
      setConfirming(false);
      await reloadCart();
      setOutcome({
        tone: 'error',
        text: 'Your cart changed in another window. Check the dates below, then try again.',
      });
    } else {
      setConfirming(false);
      answerFailure(status, response.data);
    }

    setBusy(false);
  }

  async function addLine(chosen: BookingChoice) {
    setOutcome(null);
    const response = await addShopCartLine({
      product: product.slug,
      quantity: chosen.quantity,
      branch: chosen.branch,
      pickupAt: chosen.from,
      returnAt: chosen.to,
    });
    const status: number = response.status;
    setAddErrors(fieldErrorsOf(response.data));
    if (response.status === 200) {
      setSession({ kind: 'signedIn', cart: response.data });
      const line = response.data.lines.find((l) => l.product === product.slug);
      setOutcome({ tone: 'added', heldUntil: line?.heldUntil ?? null });
    } else if (status === 409) {
      setOutcome({
        tone: 'error',
        text:
          problemDetail(response.data) ??
          'Not enough are free for these dates any more. Try other dates or fewer.',
      });
    } else {
      answerFailure(status, response.data);
    }
  }

  function answerFailure(status: number, data: unknown) {
    if (status === 400) {
      setAddErrors(fieldErrorsOf(data));
    } else if (status === 401) {
      setSession({ kind: 'signedOut' });
    } else if (status === 403) {
      setSession({
        kind: 'cannotBook',
        reason: problemDetail(data) ?? 'Your account cannot book online.',
      });
    } else {
      setOutcome({ tone: 'error', text: failureMessage(status) });
    }
  }

  async function reloadCart() {
    const response = await getShopCart();
    if (response.status === 200) {
      const cart = response.data;
      setSession({ kind: 'signedIn', cart });
      if (cart.branch && cart.pickupAt && cart.returnAt) {
        choose({
          branch: cart.branch.slug,
          from: localPart(cart.pickupAt),
          to: localPart(cart.returnAt),
        });
      }
    }
  }

  function keepCart() {
    setConfirming(false);
    if (session.kind === 'signedIn') {
      const cart = session.cart;
      if (cart.branch && cart.pickupAt && cart.returnAt) {
        choose({
          branch: cart.branch.slug,
          from: localPart(cart.pickupAt),
          to: localPart(cart.returnAt),
        });
      }
    }
  }

  const errors = { ...current?.errors, ...addErrors };
  const pickupErrors = [...(errors.from ?? []), ...(errors.pickupAt ?? [])];
  const returnErrors = [...(errors.to ?? []), ...(errors.returnAt ?? [])];
  const cart = session.kind === 'signedIn' ? session.cart : null;

  return (
    <section
      aria-labelledby="booking-heading"
      className="mt-8 rounded border border-brand-700/20 p-4"
    >
      <h2 id="booking-heading" className="text-xl font-semibold">
        Book online
      </h2>
      <p className="mt-1 text-sm">
        Choose a branch and your dates to see whether the {product.name} is free and its price. You
        pay at the branch when you pick it up.
      </p>
      <form onSubmit={submit} noValidate className="mt-4 flex flex-col gap-4">
        <div className="flex flex-col gap-1">
          <label htmlFor="field-branch" className="text-sm font-medium">
            Branch
          </label>
          <select
            id="field-branch"
            name="branch"
            value={branch}
            onChange={edit(setBranch)}
            aria-invalid={errors.branch ? true : undefined}
            aria-describedby={errors.branch ? 'field-branch-errors' : undefined}
            className="rounded border border-brand-700/40 px-3 py-2 aria-invalid:border-red-600"
          >
            <option value="">Choose a branch</option>
            {branches.map((b) => (
              <option key={b.slug} value={b.slug}>
                {b.name}
              </option>
            ))}
          </select>
          {errors.branch ? (
            <ul id="field-branch-errors" className="text-sm text-red-700">
              {errors.branch.map((error) => (
                <li key={error}>{error}</li>
              ))}
            </ul>
          ) : null}
        </div>
        {branchDetails ? <WeekHours branch={branchDetails} /> : null}
        <fieldset className="flex flex-col gap-2">
          <legend className="text-sm font-semibold">Pickup</legend>
          <div className="grid gap-3 sm:grid-cols-2">
            <Field
              name="pickupDate"
              label="Pickup date"
              type="date"
              value={pickupDate}
              onChange={pickDate(setPickupDate, pickupTime, setPickupTime, 'opensAt')}
              hint={branchDetails && pickupDate ? hoursText(branchDetails, pickupDate) : undefined}
              errors={pickupErrors}
            />
            <Field
              name="pickupTime"
              label="Pickup time"
              type="time"
              step={900}
              value={pickupTime}
              onChange={edit(setPickupTime)}
            />
          </div>
        </fieldset>
        <fieldset className="flex flex-col gap-2">
          <legend className="text-sm font-semibold">Return</legend>
          <div className="grid gap-3 sm:grid-cols-2">
            <Field
              name="returnDate"
              label="Return date"
              type="date"
              value={returnDate}
              onChange={pickDate(setReturnDate, returnTime, setReturnTime, 'closesAt')}
              hint={branchDetails && returnDate ? hoursText(branchDetails, returnDate) : undefined}
              errors={returnErrors}
            />
            <Field
              name="returnTime"
              label="Return time"
              type="time"
              step={900}
              value={returnTime}
              onChange={edit(setReturnTime)}
            />
          </div>
        </fieldset>
        <Field
          name="quantity"
          label="How many"
          type="number"
          inputMode="numeric"
          min={1}
          max={20}
          value={quantity}
          onChange={edit(setQuantity)}
          errors={errors.quantity}
        />
        <div aria-live="polite" className="flex flex-col gap-2">
          {key && !current ? <p className="text-sm">Checking…</p> : null}
          {current?.failure ? <FormMessage tone="error">{current.failure}</FormMessage> : null}
          {current?.result ? <AvailabilityAnswer result={current.result} /> : null}
          {current?.result?.band === 'None' && choice ? (
            <Alternatives
              key={key}
              choice={choice}
              product={product.slug}
              onUse={(alternative) => {
                touched.current = true;
                setOutcome(null);
                setConfirming(false);
                choose({
                  branch: alternative.branch,
                  from: localPart(alternative.from),
                  to: localPart(alternative.to),
                });
              }}
            />
          ) : null}
        </div>
        {confirming && cart?.branch && cart.pickupAt && cart.returnAt && choice ? (
          <div
            ref={confirmation}
            tabIndex={-1}
            role="group"
            aria-labelledby="change-cart-heading"
            className="flex flex-col gap-3 rounded border border-amber-300 bg-amber-50 p-4"
          >
            <h3 id="change-cart-heading" className="font-semibold">
              Change your whole cart?
            </h3>
            <p className="text-sm">
              Your cart is for {cart.branch.name}, {formatLocal(localPart(cart.pickupAt))} to{' '}
              {formatLocal(localPart(cart.returnAt))}. A cart has one branch and one period, so
              adding this moves everything in it to{' '}
              {branches.find((b) => b.slug === choice.branch)?.name ?? choice.branch},{' '}
              {formatLocal(choice.from)} to {formatLocal(choice.to)}, and holds it all again.
            </p>
            <div className="flex flex-wrap gap-3">
              <button
                type="button"
                onClick={changeCartAndAdd}
                disabled={busy}
                className="rounded bg-brand-700 px-4 py-2 text-sm font-semibold text-white hover:bg-brand-600 disabled:opacity-60"
              >
                Change my cart and add
              </button>
              <button type="button" onClick={keepCart} className="rounded border px-4 py-2 text-sm">
                Keep my cart as it is
              </button>
            </div>
          </div>
        ) : null}
        {outcome?.tone === 'error' ? <FormMessage tone="error">{outcome.text}</FormMessage> : null}
        {outcome?.tone === 'added' ? (
          <p
            role="status"
            className="rounded border border-green-200 bg-green-50 px-3 py-2 text-sm text-green-800"
          >
            Added to your cart.
            {outcome.heldUntil
              ? ` We hold it for you until ${formatTime(localPart(outcome.heldUntil).slice(11))}.`
              : null}{' '}
            <Link href="/cart" className="font-semibold underline">
              Go to your cart
            </Link>
          </p>
        ) : null}
        <BookingAction
          session={session}
          busy={busy}
          signIn={signInPath(choicePath(path, choice ?? { branch, quantity: count || undefined }))}
        />
      </form>
    </section>
  );
}

/** Whether a choice keeps the cart's branch and period. */
function sameAsCart(cart: CartResponse, choice: BookingChoice): boolean {
  return (
    cart.branch?.slug === choice.branch &&
    cart.pickupAt !== null &&
    cart.returnAt !== null &&
    localPart(cart.pickupAt) === choice.from &&
    localPart(cart.returnAt) === choice.to
  );
}

function BookingAction({
  session,
  busy,
  signIn,
}: {
  session: Session;
  busy: boolean;
  signIn: string;
}) {
  switch (session.kind) {
    case 'signedIn':
      return (
        <button
          type="submit"
          disabled={busy}
          className="self-start rounded bg-brand-700 px-4 py-2 text-sm font-semibold text-white hover:bg-brand-600 disabled:opacity-60"
        >
          Add to cart
        </button>
      );
    case 'signedOut':
      return (
        <p className="text-sm">
          <Link
            href={signIn}
            className="inline-block rounded bg-brand-700 px-4 py-2 font-semibold text-white hover:bg-brand-600"
          >
            Sign in to book
          </Link>{' '}
          We bring you back here afterwards.
        </p>
      );
    case 'cannotBook':
    case 'unknown':
      return <FormMessage tone="error">{session.reason}</FormMessage>;
    default:
      return null;
  }
}

/** The band and, when the branch has one, the list price for the choice. */
function AvailabilityAnswer({ result }: { result: PublicAvailability }) {
  const price = result.price;
  return (
    <div className="flex flex-col gap-2 rounded bg-brand-50 p-3">
      <p className="font-semibold">{bandText(result.band)}</p>
      {price ? (
        <>
          <p className="text-sm">
            List price for {result.quantity === 1 ? 'one' : result.quantity}, charged for{' '}
            {formatChargeable(price.isHalfDay, price.chargeableDays)}:
          </p>
          <dl className="grid grid-cols-[auto_1fr] gap-x-6 text-sm">
            <dt>Before tax</dt>
            <dd>{formatMoney(price.subtotal)}</dd>
            <dt>Tax ({formatRate(price.taxRate)})</dt>
            <dd>{formatMoney(price.tax)}</dd>
            <dt className="font-semibold">Total</dt>
            <dd className="font-semibold">{formatMoney(price.total)}</dd>
          </dl>
          <p className="text-xs">An account customer&apos;s own prices show in the cart.</p>
        </>
      ) : (
        <p className="text-sm">This branch has no online price for it. Call the branch for one.</p>
      )}
    </div>
  );
}

/** The branch's week, Monday first, for choosing a time it is open. */
function WeekHours({ branch }: { branch: PublicBranch }) {
  return (
    <details className="text-sm">
      <summary className="cursor-pointer">Opening hours at {branch.name}</summary>
      <dl className="mt-2 grid grid-cols-[auto_1fr] gap-x-6">
        {weekDays.map((day) => {
          const hours = branch.openingHours.find((h) => h.dayOfWeek === day);
          return (
            <div key={day} className="contents">
              <dt>{day}</dt>
              <dd>
                {hours ? `${formatTime(hours.opensAt)} to ${formatTime(hours.closesAt)}` : 'Closed'}
              </dd>
            </div>
          );
        })}
      </dl>
    </details>
  );
}
