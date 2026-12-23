import type { Metadata } from 'next';
import { CreditNotePanel } from '@/components/orders/CreditNotePanel';
import { isOrderNumber } from '@/lib/orders';

type Params = Promise<{ number: string; noteId: string }>;

export async function generateMetadata({ params }: { params: Params }): Promise<Metadata> {
  const { number } = await params;
  return {
    title: isOrderNumber(number) ? `Credit note for order ${number}` : 'Credit note not found',
  };
}

/** A credit note of one of the customer's orders (M21), read from the browser like the invoice. */
export default async function CreditNotePage({ params }: { params: Params }) {
  const { number, noteId } = await params;
  return <CreditNotePanel number={number} noteId={noteId} />;
}
