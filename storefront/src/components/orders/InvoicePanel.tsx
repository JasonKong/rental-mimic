'use client';

import Link from 'next/link';
import { useRouter } from 'next/navigation';
import { Fragment, useEffect, useState } from 'react';
import { getShopOrderInvoice } from '@/api/endpoints';
import type { InvoiceResponse } from '@/api/model';
import { failureMessage, signInPath } from '@/lib/account';
import { formatLocal, formatMoney, formatRate, localPart } from '@/lib/format';
import { isOrderNumber } from '@/lib/orders';
import { FormMessage } from '../account/Field';

type Load =
  | { kind: 'loading' }
  | { kind: 'missing' }
  | { kind: 'failed'; reason: string }
  | { kind: 'invoice'; invoice: InvoiceResponse };

/**
 * The invoice of one of the customer's orders (M16), as it was issued: the browser's print
 * button makes the copy, and the site's header and footer stay out of it.
 */
export function InvoicePanel({ number }: { number: string }) {
  const router = useRouter();
  const [load, setLoad] = useState<Load>(
    isOrderNumber(number) ? { kind: 'loading' } : { kind: 'missing' },
  );

  useEffect(() => {
    if (!isOrderNumber(number)) {
      return;
    }

    let live = true;
    getShopOrderInvoice(number)
      .then((response: { status: number; data: unknown }) => {
        if (!live) {
          return;
        }

        if (response.status === 200) {
          setLoad({ kind: 'invoice', invoice: response.data as InvoiceResponse });
        } else if (response.status === 404) {
          setLoad({ kind: 'missing' });
        } else if (response.status === 401) {
          router.replace(signInPath(`/account/orders/${number}/invoice`));
        } else {
          setLoad({ kind: 'failed', reason: failureMessage(response.status) });
        }
      })
      .catch(() => live && setLoad({ kind: 'failed', reason: failureMessage(0) }));
    return () => {
      live = false;
    };
  }, [number, router]);

  if (load.kind === 'loading') {
    return <p aria-live="polite">Loading the invoice…</p>;
  }

  if (load.kind === 'missing') {
    return (
      <>
        <h1 className="mb-6 text-3xl font-bold">Invoice not found</h1>
        <p>
          That order has no invoice yet: it is issued when the order is closed.{' '}
          <Link href={`/account/orders/${number}`} className="font-semibold underline">
            Back to the order
          </Link>
        </p>
      </>
    );
  }

  if (load.kind === 'failed') {
    return (
      <>
        <h1 className="mb-6 text-3xl font-bold">Invoice for order {number}</h1>
        <FormMessage tone="error">{load.reason}</FormMessage>
      </>
    );
  }

  const invoice = load.invoice;
  const adjustments = [
    ['Deposit paid online', invoice.depositApplied],
    ['Paid at the branch', invoice.paidAtBranch],
    ['Refunded at the branch', invoice.refundedAtBranch],
    ['Written off', invoice.writtenOff],
  ] as const;
  return (
    <article aria-label={`Invoice ${invoice.number}`} className="flex flex-col gap-6">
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
        <h1 className="text-3xl font-bold">Invoice {invoice.number}</h1>
        <p className="mt-1">
          Order {invoice.orderNumber}, issued {formatLocal(localPart(invoice.issuedAt))}
        </p>
        <p>
          {invoice.customerName}, from {invoice.branchName}
        </p>
      </div>
      <table className="w-full text-left text-sm">
        <thead>
          <tr className="border-b">
            <th scope="col" className="py-2 pr-4">
              Hire
            </th>
            <th scope="col" className="py-2 text-right">
              Net ({invoice.currency})
            </th>
          </tr>
        </thead>
        <tbody>
          {invoice.lines.map((line) => (
            <tr key={line.sku} className="border-b">
              <th scope="row" className="py-2 pr-4 font-medium">
                {line.quantity} × {line.name}
              </th>
              <td className="py-2 text-right">{line.net.amount}</td>
            </tr>
          ))}
        </tbody>
      </table>
      {invoice.charges.length > 0 ? (
        <table className="w-full text-left text-sm">
          <thead>
            <tr className="border-b">
              <th scope="col" className="py-2 pr-4">
                Charges
              </th>
              <th scope="col" className="py-2 text-right">
                Before tax
              </th>
              <th scope="col" className="py-2 text-right">
                Tax
              </th>
              <th scope="col" className="py-2 text-right">
                Total
              </th>
            </tr>
          </thead>
          <tbody>
            {invoice.charges.map((charge) => (
              <tr key={`${charge.type}-${charge.description}`} className="border-b">
                <th scope="row" className="py-2 pr-4 font-medium">
                  {charge.description}
                </th>
                <td className="py-2 text-right">{charge.net.amount}</td>
                <td className="py-2 text-right">{charge.tax.amount}</td>
                <td className="py-2 text-right">{charge.total.amount}</td>
              </tr>
            ))}
          </tbody>
        </table>
      ) : null}
      <dl className="grid max-w-sm grid-cols-[1fr_auto] gap-x-6 gap-y-1">
        <dt>Hire before tax</dt>
        <dd className="text-right">{formatMoney(invoice.subtotal)}</dd>
        <dt>Hire tax ({formatRate(invoice.taxRate)})</dt>
        <dd className="text-right">{formatMoney(invoice.hireTax)}</dd>
        {invoice.charges.length > 0 ? (
          <>
            <dt>Charges before tax</dt>
            <dd className="text-right">{formatMoney(invoice.chargesNet)}</dd>
            <dt>Charges tax</dt>
            <dd className="text-right">{formatMoney(invoice.chargesTax)}</dd>
          </>
        ) : null}
        <dt className="font-semibold">Total</dt>
        <dd className="text-right font-semibold">{formatMoney(invoice.total)}</dd>
        {adjustments
          .filter(([, money]) => Number(money.amount) !== 0)
          .map(([label, money]) => (
            <Fragment key={label}>
              <dt>{label}</dt>
              <dd className="text-right">{formatMoney(money)}</dd>
            </Fragment>
          ))}
      </dl>
      {invoice.writeOffReason ? <p>Written off: {invoice.writeOffReason}</p> : null}
    </article>
  );
}
