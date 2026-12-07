'use client';

import Link from 'next/link';
import { useRouter } from 'next/navigation';
import { useEffect, useState } from 'react';
import { listShopOrders } from '@/api/endpoints';
import type { ShopOrderSummary } from '@/api/model';
import { failureMessage, signInPath } from '@/lib/account';
import { problemDetail } from '@/lib/booking';
import { formatLocal, formatMoney, localPart } from '@/lib/format';
import { statusText } from '@/lib/orders';
import { FormMessage } from '../account/Field';

type Load =
  | { kind: 'loading' }
  | { kind: 'failed'; reason: string }
  | { kind: 'orders'; orders: ShopOrderSummary[] };

/** The signed-in customer's orders (M13), newest pickup first, each linking to its page. */
export function OrderList() {
  const router = useRouter();
  const [load, setLoad] = useState<Load>({ kind: 'loading' });

  useEffect(() => {
    let live = true;
    listShopOrders()
      .then((response) => {
        if (!live) {
          return;
        }

        const status: number = response.status;
        if (response.status === 200) {
          setLoad({ kind: 'orders', orders: response.data });
        } else if (status === 401) {
          router.replace(signInPath('/account/orders'));
        } else {
          setLoad({
            kind: 'failed',
            reason: (status === 403 && problemDetail(response.data)) || failureMessage(status),
          });
        }
      })
      .catch(() => live && setLoad({ kind: 'failed', reason: failureMessage(0) }));
    return () => {
      live = false;
    };
  }, [router]);

  if (load.kind === 'loading') {
    return <p aria-live="polite">Loading your orders…</p>;
  }

  if (load.kind === 'failed') {
    return <FormMessage tone="error">{load.reason}</FormMessage>;
  }

  if (load.orders.length === 0) {
    return (
      <p>
        You have no orders yet.{' '}
        <Link href="/equipment" className="font-semibold underline">
          Find equipment to hire
        </Link>
      </p>
    );
  }

  return (
    <table className="w-full text-left text-sm">
      <caption className="sr-only">Your orders, newest pickup first</caption>
      <thead>
        <tr className="border-b">
          <th scope="col" className="py-2 pr-4">
            Order
          </th>
          <th scope="col" className="py-2 pr-4">
            Status
          </th>
          <th scope="col" className="py-2 pr-4">
            Branch
          </th>
          <th scope="col" className="py-2 pr-4">
            Pickup
          </th>
          <th scope="col" className="py-2 pr-4">
            Return
          </th>
          <th scope="col" className="py-2 pr-4 text-right">
            Units
          </th>
          <th scope="col" className="py-2 text-right">
            Total
          </th>
        </tr>
      </thead>
      <tbody>
        {load.orders.map((order) => (
          <tr key={order.number} className="border-b align-top">
            <th scope="row" className="py-2 pr-4 font-medium">
              <Link href={`/account/orders/${order.number}`} className="underline">
                {order.number}
              </Link>
            </th>
            <td className="py-2 pr-4">{statusText(order.status)}</td>
            <td className="py-2 pr-4">{order.branch.name}</td>
            <td className="py-2 pr-4">{formatLocal(localPart(order.pickupAt))}</td>
            <td className="py-2 pr-4">{formatLocal(localPart(order.returnAt))}</td>
            <td className="py-2 pr-4 text-right">{order.units}</td>
            <td className="py-2 text-right">{formatMoney(order.total)}</td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}
