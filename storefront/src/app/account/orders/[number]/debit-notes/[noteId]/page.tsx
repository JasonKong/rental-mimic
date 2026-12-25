import type { Metadata } from 'next';
import { DebitNotePanel } from '@/components/orders/DebitNotePanel';
import { isOrderNumber } from '@/lib/orders';

type Params = Promise<{ number: string; noteId: string }>;

export async function generateMetadata({ params }: { params: Params }): Promise<Metadata> {
  const { number } = await params;
  return {
    title: isOrderNumber(number) ? `Debit note for order ${number}` : 'Debit note not found',
  };
}

/** A debit note of one of the customer's orders (M22), read from the browser like the invoice. */
export default async function DebitNotePage({ params }: { params: Params }) {
  const { number, noteId } = await params;
  return <DebitNotePanel number={number} noteId={noteId} />;
}
