import { fireEvent, screen, waitFor } from '@testing-library/react';
import type { UserEvent } from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { expect } from 'vitest';
import type { CreateHoldRequest, OrderResponse } from '../../api/model';
import {
  auckland,
  aucklandStaff,
  customerSummaryOf,
  hamilton,
  harbourBuilders,
  miniExcavator,
  productSummaryOf,
  summaryOf,
} from '../../test/fixtures';
import { server, signedInAs } from '../../test/server';
import {
  excavatorHold,
  openTuesdayToThursday,
  orderQuote,
  reservedEvents,
  reservedOrder,
} from './orderTestData';

export interface FormRequests {
  /** The group of the holds served: a new one for every test. */
  holdGroupId: string;
  quotes: unknown[];
  availability: URLSearchParams[];
  /** Availability for the order being edited, which counts its own units as free. */
  orderAvailability: { orderId: string; params: URLSearchParams }[];
  holds: { body: CreateHoldRequest; key: string | null }[];
  /** The groups released, the served one only: a test's cleanup can land in the next test. */
  released: string[];
}

/**
 * What the order form reads: the branches, customers and products for its pickers, the branch
 * calendar, availability, the live price, holds, and the order it lands on afterwards.
 */
export function serveOrderForm({
  order = reservedOrder,
  hold,
}: { order?: OrderResponse; hold?: () => Response } = {}) {
  const held = { ...excavatorHold, groupId: crypto.randomUUID() };
  const requests: FormRequests = {
    holdGroupId: held.groupId,
    quotes: [],
    availability: [],
    orderAvailability: [],
    holds: [],
    released: [],
  };
  server.use(
    signedInAs(aucklandStaff),
    http.get('/api/branches', () =>
      HttpResponse.json({
        items: [summaryOf(auckland), { ...hamilton, isActive: true }],
        page: 1,
        pageSize: 100,
        total: 2,
      }),
    ),
    http.get('/api/customers', () =>
      HttpResponse.json({
        items: [customerSummaryOf(harbourBuilders)],
        page: 1,
        pageSize: 20,
        total: 1,
      }),
    ),
    http.get(`/api/customers/${harbourBuilders.id}`, () => HttpResponse.json(harbourBuilders)),
    http.get('/api/products', () =>
      HttpResponse.json({
        items: [productSummaryOf(miniExcavator)],
        page: 1,
        pageSize: 20,
        total: 1,
      }),
    ),
    http.get(`/api/products/${miniExcavator.id}`, () => HttpResponse.json(miniExcavator)),
    http.get(`/api/branches/${auckland.id}/calendar`, () =>
      HttpResponse.json(openTuesdayToThursday),
    ),
    http.get('/api/availability', ({ request }) => {
      const params = new URL(request.url).searchParams;
      requests.availability.push(params);
      return HttpResponse.json({
        branchId: auckland.id,
        productId: miniExcavator.id,
        from: params.get('from'),
        to: params.get('to'),
        inService: 3,
        free: 2,
        freeAssetIds: [70, 71],
      });
    }),
    http.get('/api/orders/:id/availability', ({ request, params }) => {
      const query = new URL(request.url).searchParams;
      requests.orderAvailability.push({ orderId: String(params.id), params: query });
      return HttpResponse.json({
        branchId: auckland.id,
        productId: miniExcavator.id,
        from: query.get('from'),
        to: query.get('to'),
        inService: 3,
        free: 3,
        freeAssetIds: [70, 71, 72],
      });
    }),
    http.post('/api/pricing/quote', async ({ request }) => {
      requests.quotes.push(await request.json());
      return HttpResponse.json(orderQuote);
    }),
    http.post('/api/availability/holds', async ({ request }) => {
      requests.holds.push({
        body: (await request.json()) as CreateHoldRequest,
        key: request.headers.get('Idempotency-Key'),
      });
      return hold ? hold() : HttpResponse.json(held, { status: 201 });
    }),
    http.delete('/api/availability/holds/:groupId', ({ params }) => {
      if (params.groupId === held.groupId) {
        requests.released.push(held.groupId);
      }

      return new HttpResponse(null, { status: 204 });
    }),
    http.get(`/api/orders/${order.id}`, () => HttpResponse.json(order)),
    http.get(`/api/orders/${order.id}/events`, () => HttpResponse.json(reservedEvents)),
    http.get(`/api/orders/${order.id}/reminders`, () =>
      HttpResponse.json({ branchRemindersEnabled: true, customerHasEmail: true, sent: [] }),
    ),
  );
  return requests;
}

export const next = () => screen.getByRole('button', { name: 'Next' });

/** Picks the period on the dates step, as the browser's date-time boxes report it. */
export function choosePeriod(pickupAt = '2027-03-02T08:00', returnAt = '2027-03-04T17:00') {
  fireEvent.change(screen.getByLabelText('Pickup'), { target: { value: pickupAt } });
  fireEvent.change(screen.getByLabelText('Return'), { target: { value: returnAt } });
}

/** Fills in a new order for two mini excavators, Tuesday to Thursday, and opens the review. */
export async function fillNewOrder(user: UserEvent) {
  await user.click(await screen.findByRole('combobox', { name: 'Customer' }));
  await user.click(await screen.findByTitle('CUS-00042 Harbour Builders Ltd (12.5% off)'));
  await waitFor(() => expect(next()).toBeEnabled());
  await user.click(next());

  choosePeriod();
  await user.click(next());

  await user.click(screen.getByRole('combobox', { name: 'Add a product' }));
  await user.click(await screen.findByTitle('EXC-17 Mini excavator'));
  const quantity = await screen.findByLabelText('Quantity of line 1');
  await user.clear(quantity);
  await user.type(quantity, '2');
  await screen.findByText('NZD 1014.30');
  await user.click(next());
}
