import type { Metadata } from 'next';
import { OrderList } from '@/components/orders/OrderList';

export const metadata: Metadata = { title: 'Your orders' };

export default function OrdersPage() {
  return (
    <>
      <h1 className="mb-6 text-3xl font-bold">Your orders</h1>
      <OrderList />
    </>
  );
}
