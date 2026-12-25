'use client';

import Link from 'next/link';
import { useRouter } from 'next/navigation';
import { useEffect, useState } from 'react';
import { getShopOrderDebitNotes } from '@/api/endpoints';
import type { DebitNoteResponse } from '@/api/model';
import { failureMessage, signInPath } from '@/lib/account';
import { formatLocal, formatMoney, formatRate, localPart } from '@/lib/format';
import { isOrderNumber } from '@/lib/orders';
import { FormMessage } from '../account/Field';

type Load =
  | { kind: 'loading' }
  | { kind: 'missing' }
  | { kind: 'failed'; reason: string }
  | { kind: 'note'; note: DebitNoteResponse };

/**
 * One debit note of the customer's order (M22), as it was issued: the browser's print button
 * makes the copy, like the invoice.
 */
export function DebitNotePanel({ number, noteId }: { number: string; noteId: string }) {
  const router = useRouter();
  const [load, setLoad] = useState<Load>(
    isOrderNumber(number) ? { kind: 'loading' } : { kind: 'missing' },
  );

  useEffect(() => {
    if (!isOrderNumber(number)) {
      return;
    }

    let live = true;
    getShopOrderDebitNotes(number)
      .then((response: { status: number; data: unknown }) => {
        if (!live) {
          return;
        }

        if (response.status === 200) {
          const note = (response.data as DebitNoteResponse[]).find((n) => String(n.id) === noteId);
          setLoad(note ? { kind: 'note', note } : { kind: 'missing' });
        } else if (response.status === 404) {
          setLoad({ kind: 'missing' });
        } else if (response.status === 401) {
          router.replace(signInPath(`/account/orders/${number}/debit-notes/${noteId}`));
        } else {
          setLoad({ kind: 'failed', reason: failureMessage(response.status) });
        }
      })
      .catch(() => live && setLoad({ kind: 'failed', reason: failureMessage(0) }));
    return () => {
      live = false;
    };
  }, [noteId, number, router]);

  if (load.kind === 'loading') {
    return <p aria-live="polite">Loading the debit note…</p>;
  }

  if (load.kind === 'missing') {
    return (
      <>
        <h1 className="mb-6 text-3xl font-bold">Debit note not found</h1>
        <p>
          <Link href="/account/orders" className="font-semibold underline">
            Back to your orders
          </Link>
        </p>
      </>
    );
  }

  if (load.kind === 'failed') {
    return (
      <>
        <h1 className="mb-6 text-3xl font-bold">Debit note for order {number}</h1>
        <FormMessage tone="error">{load.reason}</FormMessage>
      </>
    );
  }

  const note = load.note;
  return (
    <article aria-label={`Debit note ${note.number}`} className="flex flex-col gap-6">
      <div className="no-print flex justify-between">
        <Link href={`/account/orders/${number}`} className="underline">
          Back to the order
        </Link>
        <button
          type="button"
          onClick={() => window.print()}
          className="rounded border px-4 py-2 text-sm font-semibold"
        >
          Print
        </button>
      </div>
      <div>
        <h1 className="text-3xl font-bold">Debit note {note.number}</h1>
        <p className="mt-1">
          Against invoice {note.invoiceNumber} of order {note.orderNumber}, issued{' '}
          {formatLocal(localPart(note.issuedAt))}
        </p>
        <p>
          {note.customerName}, from {note.branchName}
        </p>
        <p>{note.reason}</p>
        {note.reversesNumber ? <p>Takes back credit note {note.reversesNumber}.</p> : null}
      </div>
      <table className="w-full text-left text-sm">
        <thead>
          <tr className="border-b">
            <th scope="col" className="py-2 pr-4">
              Charged
            </th>
            <th scope="col" className="py-2 text-right">
              Before tax
            </th>
          </tr>
        </thead>
        <tbody>
          {note.lines.map((line, index) => (
            <tr key={index} className="border-b">
              <th scope="row" className="py-2 pr-4 font-medium">
                {line.description}
              </th>
              <td className="py-2 text-right">{formatMoney(line.net)}</td>
            </tr>
          ))}
        </tbody>
      </table>
      <dl className="grid max-w-sm grid-cols-[1fr_auto] gap-x-6 gap-y-1">
        <dt>Hire before tax</dt>
        <dd className="text-right">{formatMoney(note.hireNet)}</dd>
        <dt>Hire tax ({formatRate(note.taxRate)})</dt>
        <dd className="text-right">{formatMoney(note.hireTax)}</dd>
        <dt>Charges before tax</dt>
        <dd className="text-right">{formatMoney(note.chargesNet)}</dd>
        <dt>Charges tax</dt>
        <dd className="text-right">{formatMoney(note.chargesTax)}</dd>
        <dt className="font-semibold">Total added</dt>
        <dd className="text-right font-semibold">{formatMoney(note.total)}</dd>
      </dl>
    </article>
  );
}
