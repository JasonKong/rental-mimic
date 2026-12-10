'use client';

import { useEffect, useState } from 'react';
import { listPublicAlternatives } from '@/api/endpoints';
import type { PublicAlternative } from '@/api/model';
import { type BookingChoice } from '@/lib/booking';
import { formatChargeable, formatLocal, formatMoney, localPart } from '@/lib/format';

type State =
  { kind: 'loading' } | { kind: 'failed' } | { kind: 'done'; alternatives: PublicAlternative[] };

/** What a choice that is not free could be instead, in words. */
export function describeAlternative(alternative: PublicAlternative): string {
  if (alternative.shiftDays === 0) {
    return `${alternative.branchName}, on your dates`;
  }

  const days = Math.abs(alternative.shiftDays);
  const way = alternative.shiftDays < 0 ? 'earlier' : 'later';
  return `${alternative.branchName}, ${days === 1 ? '1 day' : `${days} days`} ${way}`;
}

/**
 * When the choice is not free (M18): the same dates at other branches and nearby dates at this
 * one, each with how much is left and its list price. Choosing one fills the panel with it. The
 * parent gives it a new `key` for each choice, so it starts again from loading.
 */
export function Alternatives({
  choice,
  product,
  onUse,
}: {
  choice: BookingChoice;
  product: string;
  onUse: (alternative: PublicAlternative) => void;
}) {
  const [state, setState] = useState<State>({ kind: 'loading' });
  const key = `${choice.branch}|${choice.from}|${choice.to}|${choice.quantity}`;

  useEffect(() => {
    let live = true;
    listPublicAlternatives({ ...choice, product })
      .then((response) => {
        if (!live) {
          return;
        }

        setState(
          response.status === 200
            ? { kind: 'done', alternatives: response.data }
            : { kind: 'failed' },
        );
      })
      .catch(() => live && setState({ kind: 'failed' }));
    return () => {
      live = false;
    };
    // The choice is new on each render; its key says when it changed.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [key, product]);

  if (state.kind === 'loading') {
    return <p className="text-sm">Looking for other options…</p>;
  }

  if (state.kind === 'failed') {
    return null;
  }

  if (state.alternatives.length === 0) {
    return (
      <p className="text-sm">
        Nothing else is free nearby. Try fewer units, other dates or call a branch.
      </p>
    );
  }

  return (
    <section aria-label="Other options" className="flex flex-col gap-2">
      <h3 className="text-sm font-semibold">Other options for this product</h3>
      <ul className="flex flex-col gap-2">
        {state.alternatives.map((alternative) => (
          <li
            key={`${alternative.branch}|${alternative.from}`}
            className="flex flex-wrap items-center justify-between gap-2 rounded border border-brand-100 p-2 text-sm"
          >
            <span>
              <span className="block font-medium">{describeAlternative(alternative)}</span>
              <span className="block">
                {formatLocal(localPart(alternative.from))} to{' '}
                {formatLocal(localPart(alternative.to))}
              </span>
              <span className="block">
                {alternative.band === 'Few' ? 'Only a few left' : 'Available'}
                {alternative.price &&
                  `, ${formatMoney(alternative.price.total)} with tax for ${formatChargeable(alternative.price.isHalfDay, alternative.price.chargeableDays)}`}
              </span>
            </span>
            <button
              type="button"
              onClick={() => onUse(alternative)}
              className="rounded border border-brand-600 px-3 py-1 font-semibold text-brand-700 hover:bg-brand-50"
            >
              Use these dates
            </button>
          </li>
        ))}
      </ul>
    </section>
  );
}
