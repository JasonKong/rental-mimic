'use client';

import { type FormEvent, useEffect, useState } from 'react';
import { getPublicBranch, setShopCart } from '@/api/endpoints';
import type { CartResponse, PublicBranch, PublicBranchSummary } from '@/api/model';
import { failureMessage, type FieldErrors, fieldErrorsOf, formValues } from '@/lib/account';
import { hoursText, ifMatch, joinLocal, problemProduct } from '@/lib/booking';
import { localPart } from '@/lib/format';
import { Field, FormMessage, SubmitButton } from '../account/Field';

interface CartPeriodFormProps {
  cart: CartResponse;
  branches: PublicBranchSummary[];
  onChanged: (cart: CartResponse) => void;
  /** The cart changed somewhere else: read it again. */
  onStale: () => Promise<void>;
}

/**
 * Moves the whole cart to another branch or period (M13), with the cart's version. Every line is
 * held again at once; if one cannot be, nothing changes and the form names it.
 */
export function CartPeriodForm({ cart, branches, onChanged, onStale }: CartPeriodFormProps) {
  const pickup = cart.pickupAt ? localPart(cart.pickupAt) : '';
  const back = cart.returnAt ? localPart(cart.returnAt) : '';
  const [branch, setBranch] = useState(cart.branch?.slug ?? '');
  const [pickupDate, setPickupDate] = useState(pickup.slice(0, 10));
  const [returnDate, setReturnDate] = useState(back.slice(0, 10));
  const [details, setDetails] = useState<PublicBranch | null>(null);
  const [errors, setErrors] = useState<FieldErrors>({});
  const [message, setMessage] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    if (!branch) {
      return;
    }

    let live = true;
    getPublicBranch(branch)
      .then((response) => live && setDetails(response.status === 200 ? response.data : null))
      .catch(() => undefined);
    return () => {
      live = false;
    };
  }, [branch]);

  async function submit(event: FormEvent<HTMLFormElement>) {
    const values = formValues(event);
    const pickupAt = joinLocal(values.pickupDate ?? '', values.pickupTime ?? '');
    const returnAt = joinLocal(values.returnDate ?? '', values.returnTime ?? '');
    if (!cart.version || !pickupAt || !returnAt || !values.branch) {
      setMessage('Choose a branch, a pickup date and time, and a return date and time.');
      return;
    }

    setBusy(true);
    setMessage(null);
    const response = await setShopCart(
      { branch: values.branch, pickupAt, returnAt },
      { headers: ifMatch(cart.version) },
    );
    setBusy(false);
    const status: number = response.status;
    setErrors(fieldErrorsOf(response.data));
    if (response.status === 200) {
      onChanged(response.data);
    } else if (status === 409) {
      const slug = problemProduct(response.data);
      const name = cart.lines.find((line) => line.product === slug)?.name ?? 'Something';
      setMessage(`${name} cannot be held for those, so your cart has not changed.`);
    } else if (status === 412) {
      await onStale();
      setMessage('Your cart changed in another window. Check it, then try again.');
    } else if (status !== 400) {
      setMessage(failureMessage(status));
    }
  }

  const visible = details && details.slug === branch ? details : null;
  return (
    <form onSubmit={submit} noValidate className="mt-3 flex max-w-xl flex-col gap-4">
      {message ? <FormMessage tone="error">{message}</FormMessage> : null}
      <div className="flex flex-col gap-1">
        <label htmlFor="field-branch" className="text-sm font-medium">
          Branch
        </label>
        <select
          id="field-branch"
          name="branch"
          value={branch}
          onChange={(event) => setBranch(event.target.value)}
          aria-invalid={errors.branch ? true : undefined}
          aria-describedby={errors.branch ? 'field-branch-errors' : undefined}
          className="rounded border border-brand-700/40 px-3 py-2 aria-invalid:border-red-600"
        >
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
      <div className="grid gap-3 sm:grid-cols-2">
        <Field
          name="pickupDate"
          label="Pickup date"
          type="date"
          value={pickupDate}
          onChange={(event) => setPickupDate(event.target.value)}
          hint={visible && pickupDate ? hoursText(visible, pickupDate) : undefined}
          errors={errors.pickupAt}
        />
        <Field
          name="pickupTime"
          label="Pickup time"
          type="time"
          step={900}
          defaultValue={pickup.slice(11, 16)}
        />
        <Field
          name="returnDate"
          label="Return date"
          type="date"
          value={returnDate}
          onChange={(event) => setReturnDate(event.target.value)}
          hint={visible && returnDate ? hoursText(visible, returnDate) : undefined}
          errors={errors.returnAt}
        />
        <Field
          name="returnTime"
          label="Return time"
          type="time"
          step={900}
          defaultValue={back.slice(11, 16)}
        />
      </div>
      <SubmitButton busy={busy}>Move my whole cart</SubmitButton>
    </form>
  );
}
