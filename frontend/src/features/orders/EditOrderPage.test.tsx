import { screen, waitFor } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { OrderResponse } from '../../api/model';
import { renderApp } from '../../test/renderApp';
import { problem, server } from '../../test/server';
import { next, serveOrderForm } from './orderFormTestKit';
import { reservedOrder, returnedOrder } from './orderTestData';

const path = `/orders/${reservedOrder.id}/edit`;

/** PUT /api/orders/500 records what it is sent and answers with `answer`. */
function acceptUpdate(
  answer: () => Response = () =>
    HttpResponse.json({ ...reservedOrder, version: 'AAAAAAAAG9P=', notes: null }),
) {
  const sent: { body?: unknown; ifMatch?: string | null; key?: string | null } = {};
  server.use(
    http.put(`/api/orders/${reservedOrder.id}`, async ({ request }) => {
      sent.ifMatch = request.headers.get('If-Match');
      sent.key = request.headers.get('Idempotency-Key');
      sent.body = await request.json();
      return answer();
    }),
  );
  return sent;
}

/** Goes to the review with one excavator instead of two and no notes. */
async function editToReview(user: ReturnType<typeof renderApp>['user']) {
  expect(
    await screen.findByRole('heading', { name: 'Edit order AKL01-000123' }),
  ).toBeInTheDocument();
  expect(screen.getByText('AKL01 Auckland')).toBeInTheDocument();
  expect(screen.queryByRole('combobox', { name: 'Branch' })).not.toBeInTheDocument();
  expect(await screen.findByText('CUS-00042 Harbour Builders Ltd (12.5% off)')).toBeInTheDocument();
  await user.click(next());

  expect(screen.getByLabelText('Pickup')).toHaveValue('2027-03-02T08:00');
  expect(screen.getByLabelText('Return')).toHaveValue('2027-03-04T17:00');
  await user.click(next());

  expect(
    screen.getByText(
      'The free counts include the units this order has. Saving gives them up and allocates again, preferring the same units.',
    ),
  ).toBeInTheDocument();
  expect(await screen.findByText('3 of 3 free')).toBeInTheDocument();
  const quantity = screen.getByLabelText('Quantity of line 1');
  expect(quantity).toHaveValue('2');
  await user.clear(quantity);
  await user.type(quantity, '1');
  await user.click(next());

  const notes = await screen.findByLabelText('Notes (optional)');
  expect(notes).toHaveValue('Deliver to the site gate before 09:00.');
  await user.clear(notes);
}

describe('editing an order', () => {
  it('saves the changes with the version that was loaded, and holds nothing', async () => {
    const requests = serveOrderForm();
    const sent = acceptUpdate();
    const { router, user } = renderApp(path);
    await editToReview(user);

    await user.click(screen.getByRole('button', { name: 'Save changes' }));

    expect(await screen.findByText('Order AKL01-000123 saved.')).toBeInTheDocument();
    expect(sent.body).toEqual({
      customerId: 42,
      pickupAt: '2027-03-02T08:00',
      returnAt: '2027-03-04T17:00',
      lines: [{ productId: 50, quantity: 1 }],
      notes: null,
    });
    expect(sent.ifMatch).toBe(`"${reservedOrder.version}"`);
    expect(sent.key).toMatch(/^[0-9a-f-]{36}$/);
    expect(requests.holds).toEqual([]);
    expect(requests.availability).toEqual([]);
    expect(
      requests.orderAvailability.map(({ orderId, params }) => [
        orderId,
        Object.fromEntries(params),
      ]),
    ).toContainEqual([
      String(reservedOrder.id),
      { productId: '50', from: '2027-03-02T08:00', to: '2027-03-04T17:00' },
    ]);
    expect(screen.queryByRole('button', { name: 'Confirm order' })).not.toBeInTheDocument();
    await waitFor(() => expect(router.state.location.pathname).toBe(`/orders/${reservedOrder.id}`));
  });

  it('stays on the review when the order cannot have its units', async () => {
    serveOrderForm();
    acceptUpdate(() =>
      problem(409, 'NOT_AVAILABLE', 'Not enough EXC-17 are free for the order: 0 of 1.'),
    );
    const { router, user } = renderApp(path);
    await editToReview(user);

    await user.click(screen.getByRole('button', { name: 'Save changes' }));

    expect(
      await screen.findByText('Not enough EXC-17 are free for the order: 0 of 1.'),
    ).toBeInTheDocument();
    expect(router.state.location.pathname).toBe(path);
  });

  it('goes back to the order when someone else changed it', async () => {
    serveOrderForm();
    acceptUpdate(() => problem(412, 'STALE_VERSION', 'The order has changed since it was loaded.'));
    const { router, user } = renderApp(path);
    await editToReview(user);

    await user.click(screen.getByRole('button', { name: 'Save changes' }));

    expect(await screen.findByText('Someone else changed this order.')).toBeInTheDocument();
    await waitFor(() => expect(router.state.location.pathname).toBe(`/orders/${reservedOrder.id}`));
  });

  it('says when the order can no longer be edited', async () => {
    serveOrderForm({ order: returnedOrder as OrderResponse });

    renderApp(path);

    expect(await screen.findByText('Order AKL01-000123 cannot be edited.')).toBeInTheDocument();
    expect(
      screen.getByText('It is returned: only quotes and reserved orders change.'),
    ).toBeInTheDocument();
  });
});
