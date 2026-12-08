import type { Metadata } from 'next';
import { OrderPanel } from '@/components/orders/OrderPanel';
import { isOrderNumber } from '@/lib/orders';

type Params = Promise<{ number: string }>;
type Search = Promise<Record<string, string | string[] | undefined>>;

export async function generateMetadata({ params }: { params: Params }): Promise<Metadata> {
  const { number } = await params;
  return { title: isOrderNumber(number) ? `Order ${number}` : 'Order not found' };
}

/** One of the customer's orders (M13), read from the browser like the rest of the account. */
export default async function OrderPage({
  params,
  searchParams,
}: {
  params: Params;
  searchParams: Search;
}) {
  const { number } = await params;
  const { placed, paid } = await searchParams;
  return <OrderPanel number={number} placed={placed === '1'} paid={paid === '1'} />;
}
