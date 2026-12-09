import type { Metadata } from 'next';
import { InvoicePanel } from '@/components/orders/InvoicePanel';
import { isOrderNumber } from '@/lib/orders';

type Params = Promise<{ number: string }>;

export async function generateMetadata({ params }: { params: Params }): Promise<Metadata> {
  const { number } = await params;
  return { title: isOrderNumber(number) ? `Invoice for order ${number}` : 'Invoice not found' };
}

/** The invoice of one of the customer's orders (M16), read from the browser like the rest of the account. */
export default async function InvoicePage({ params }: { params: Params }) {
  const { number } = await params;
  return <InvoicePanel number={number} />;
}
