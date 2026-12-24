'use client';

import Link from 'next/link';
import { useEffect, useState } from 'react';
import { getShopOrderCreditNotes } from '@/api/endpoints';
import type { CreditNoteResponse } from '@/api/model';
import { formatLocal, formatMoney, localPart } from '@/lib/format';
import { FormMessage } from '../account/Field';

/** The credit notes of one of the customer's orders (M21), each with a link to the page that prints. */
export function CreditNoteLinks({ number }: { number: string }) {
  const [notes, setNotes] = useState<CreditNoteResponse[] | null>(null);
  const [failed, setFailed] = useState(false);

  useEffect(() => {
    let live = true;
    getShopOrderCreditNotes(number)
      .then((response: { status: number; data: unknown }) => {
        if (!live) {
          return;
        }

        if (response.status === 200) {
          setNotes(response.data as CreditNoteResponse[]);
        } else {
          setFailed(true);
        }
      })
      .catch(() => live && setFailed(true));
    return () => {
      live = false;
    };
  }, [number]);

  if (failed) {
    return (
      <FormMessage tone="error">
        The credit notes could not be loaded. Reload the page to try again.
      </FormMessage>
    );
  }

  if (notes === null) {
    return <p aria-live="polite">Loading the credit notes…</p>;
  }

  return (
    <ul className="flex flex-col gap-1">
      {notes.map((note) => (
        <li key={note.id}>
          <Link href={`/account/orders/${number}/credit-notes/${note.id}`} className="underline">
            Credit note {note.number}
          </Link>
          , {formatMoney(note.total)}, issued {formatLocal(localPart(note.issuedAt))}
        </li>
      ))}
    </ul>
  );
}
