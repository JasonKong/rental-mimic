'use client';

import Link from 'next/link';
import { useEffect, useState } from 'react';
import { getShopOrderDebitNotes } from '@/api/endpoints';
import type { DebitNoteResponse } from '@/api/model';
import { formatLocal, formatMoney, localPart } from '@/lib/format';
import { FormMessage } from '../account/Field';

/** The debit notes of one of the customer's orders (M22), each with a link to the page that prints. */
export function DebitNoteLinks({ number }: { number: string }) {
  const [notes, setNotes] = useState<DebitNoteResponse[] | null>(null);
  const [failed, setFailed] = useState(false);

  useEffect(() => {
    let live = true;
    getShopOrderDebitNotes(number)
      .then((response: { status: number; data: unknown }) => {
        if (!live) {
          return;
        }

        if (response.status === 200) {
          setNotes(response.data as DebitNoteResponse[]);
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
        The debit notes could not be loaded. Reload the page to try again.
      </FormMessage>
    );
  }

  if (notes === null) {
    return <p aria-live="polite">Loading the debit notes…</p>;
  }

  return (
    <ul className="flex flex-col gap-1">
      {notes.map((note) => (
        <li key={note.id}>
          <Link href={`/account/orders/${number}/debit-notes/${note.id}`} className="underline">
            Debit note {note.number}
          </Link>
          , {formatMoney(note.total)}, issued {formatLocal(localPart(note.issuedAt))}
        </li>
      ))}
    </ul>
  );
}
