import { screen, waitFor } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { renderApp } from '../../test/renderApp';
import { problem, server } from '../../test/server';
import { choosePeriod, fillNewOrder, next, serveOrderForm } from './orderFormTestKit';
import { quoteOrder, reservedOrder } from './orderTestData';

const newOrder = {
  branchId: 10,
  customerId: 42,
  pickupAt: '2027-03-02T08:00',
  returnAt: '2027-03-04T17:00',
  lines: [{ productId: 50, quantity: 2 }],
  notes: 'Gate code 1234',
};

/** POST /api/orders records what it is sent and answers with `answer`. */
function acceptCreate(
  answer: () => Response = () => HttpResponse.json(quoteOrder, { status: 201 }),
) {
  const sent: { body?: unknown; key?: string | null; count: number } = { count: 0 };
  server.use(
    http.post('/api/orders', async ({ request }) => {
      sent.count += 1;
      sent.key = request.headers.get('Idempotency-Key');
      sent.body = await request.json();
      return answer();
    }),
  );
  return sent;
}

/** POST /api/orders/500/confirm records what it is sent and answers with `answer`. */
function acceptConfirm(answer: () => Response = () => HttpResponse.json(reservedOrder)) {
  const sent: { body?: unknown; ifMatch?: string | null; key?: string | null; count: number } = {
    count: 0,
  };
  server.use(
    http.post(`/api/orders/${quoteOrder.id}/confirm`, async ({ request }) => {
      sent.count += 1;
      sent.key = request.headers.get('Idempotency-Key');
      sent.ifMatch = request.headers.get('If-Match');
      sent.body = await request.json();
      return answer();
    }),
  );
  return sent;
}

describe('new order form', () => {
  it('goes through the steps with live availability and price, and holds the units to review', async () => {
    const requests = serveOrderForm();
    const { user } = renderApp('/orders/new');

    expect(await screen.findByText('AKL01 Auckland')).toBeInTheDocument();
    expect(next()).toBeDisabled();
    expect(screen.getByText('Choose a customer.')).toBeInTheDocument();
    await user.click(screen.getByRole('combobox', { name: 'Branch' }));
    expect(screen.queryByTitle('HLZ01 Hamilton')).not.toBeInTheDocument();
    await user.click(screen.getByRole('combobox', { name: 'Customer' }));
    await user.click(await screen.findByTitle('CUS-00042 Harbour Builders Ltd (12.5% off)'));
    await user.click(next());

    choosePeriod('2027-03-02T08:00', '2027-03-02T08:00');
    expect(await screen.findByText('Return after the pickup.')).toBeInTheDocument();
    expect(next()).toBeDisabled();
    choosePeriod();
    expect(await screen.findByText('Tue 2 Mar: open 7:30 am to 5:00 pm')).toBeInTheDocument();
    expect(screen.getByText('Thu 4 Mar: open 7:30 am to 5:00 pm')).toBeInTheDocument();
    expect(
      screen.getByText("Times are on the branch's clock (Pacific/Auckland)."),
    ).toBeInTheDocument();
    await user.click(next());

    expect(screen.getByText('Add a product.')).toBeInTheDocument();
    await user.click(screen.getByRole('combobox', { name: 'Add a product' }));
    await user.click(await screen.findByTitle('EXC-17 Mini excavator'));
    expect(await screen.findByText('2 of 3 free')).toBeInTheDocument();
    expect(Object.fromEntries(requests.availability.at(-1) ?? [])).toEqual({
      branchId: '10',
      productId: '50',
      from: '2027-03-02T08:00',
      to: '2027-03-04T17:00',
    });
    expect(requests.orderAvailability).toEqual([]);
    const quantity = screen.getByLabelText('Quantity of line 1');
    await user.clear(quantity);
    await user.type(quantity, '3');
    expect(await screen.findByText('Not enough free')).toBeInTheDocument();
    await user.clear(quantity);
    await user.type(quantity, '2');
    expect(await screen.findByText('NZD 1014.30')).toBeInTheDocument();
    await waitFor(() =>
      expect(requests.quotes.at(-1)).toEqual({
        branchId: 10,
        customerId: 42,
        pickupAt: '2027-03-02T08:00',
        returnAt: '2027-03-04T17:00',
        lines: [{ productId: 50, quantity: 2 }],
      }),
    );
    expect(screen.queryByText('Not enough free')).not.toBeInTheDocument();
    await user.click(next());

    expect(await screen.findByText('Units held for this order until 8:15 am')).toBeInTheDocument();
    expect(screen.getByText('EXC-17 Mini excavator: EXC-0001, EXC-0002')).toBeInTheDocument();
    expect(requests.holds).toEqual([
      {
        body: {
          branchId: 10,
          productId: 50,
          quantity: 2,
          startAt: '2027-03-02T08:00',
          endAt: '2027-03-04T17:00',
        },
        key: expect.stringMatching(/^[0-9a-f-]{36}$/) as string,
      },
    ]);
    expect(screen.getByText('CUS-00042 Harbour Builders Ltd, 12.5% discount')).toBeInTheDocument();
  });

  it('releases the holds when it goes back from the review', async () => {
    const requests = serveOrderForm();
    const { user } = renderApp('/orders/new');
    await fillNewOrder(user);
    await screen.findByText('Units held for this order until 8:15 am');

    await user.click(screen.getByRole('button', { name: 'Back' }));

    await waitFor(() => expect(requests.released).toEqual([requests.holdGroupId]));
    expect(screen.getByLabelText('Quantity of line 1')).toHaveValue('2');
  });

  it('saves a quote with its notes and releases the holds', async () => {
    const requests = serveOrderForm({ order: quoteOrder });
    const sent = acceptCreate();
    const { router, user } = renderApp('/orders/new');
    await fillNewOrder(user);
    await screen.findByText('Units held for this order until 8:15 am');

    await user.type(screen.getByLabelText('Notes (optional)'), '  Gate code 1234 ');
    await user.click(screen.getByRole('button', { name: 'Save as quote' }));

    expect(await screen.findByText('Quote AKL01-000123 saved.')).toBeInTheDocument();
    expect(sent.body).toEqual(newOrder);
    expect(sent.key).toMatch(/^[0-9a-f-]{36}$/);
    expect(requests.released).toEqual([requests.holdGroupId]);
    await waitFor(() => expect(router.state.location.pathname).toBe(`/orders/${quoteOrder.id}`));
  });

  it('confirms the order and converts the holds it placed', async () => {
    const requests = serveOrderForm();
    acceptCreate();
    const confirmed = acceptConfirm();
    const { router, user } = renderApp('/orders/new');
    await fillNewOrder(user);
    await screen.findByText('Units held for this order until 8:15 am');

    await user.click(screen.getByRole('button', { name: 'Confirm order' }));

    expect(await screen.findByText('Order AKL01-000123 confirmed.')).toBeInTheDocument();
    expect(confirmed).toMatchObject({
      count: 1,
      ifMatch: `"${quoteOrder.version}"`,
      body: { holdGroupIds: [requests.holdGroupId] },
    });
    await waitFor(() => expect(router.state.location.pathname).toBe(`/orders/${reservedOrder.id}`));
    expect(await screen.findByText('Reserved', { selector: '.ant-tag' })).toBeInTheDocument();
    expect(requests.released).toEqual([]);
  });

  it('leaves a quote when the units are not available to confirm it', async () => {
    serveOrderForm({ order: quoteOrder });
    acceptCreate();
    acceptConfirm(() =>
      problem(409, 'NOT_AVAILABLE', 'Not enough EXC-17 are free for the order: 1 of 2.'),
    );
    const { router, user } = renderApp('/orders/new');
    await fillNewOrder(user);
    await screen.findByText('Units held for this order until 8:15 am');

    await user.click(screen.getByRole('button', { name: 'Confirm order' }));

    expect(
      await screen.findByText('Quote AKL01-000123 was saved but not confirmed.'),
    ).toBeInTheDocument();
    expect(
      screen.getByText('Not enough EXC-17 are free for the order: 1 of 2.'),
    ).toBeInTheDocument();
    await waitFor(() => expect(router.state.location.pathname).toBe(`/orders/${quoteOrder.id}`));
    expect(await screen.findByText('Quote', { selector: '.ant-tag' })).toBeInTheDocument();
  });

  it('says which lines it could not hold', async () => {
    serveOrderForm({
      hold: () => problem(409, 'NOT_AVAILABLE', 'Only 1 of 2 units is free for the period.'),
    });
    const { user } = renderApp('/orders/new');

    await fillNewOrder(user);

    expect(
      await screen.findByText(
        'Some units could not be held. Confirming needs them to be free; a quote does not.',
      ),
    ).toBeInTheDocument();
    expect(
      screen.getByText('EXC-17 Mini excavator: Only 1 of 2 units is free for the period.'),
    ).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Confirm order' })).toBeEnabled();
  });

  it('lists the fields the API did not accept, and creates the order only once', async () => {
    serveOrderForm();
    let refuse = true;
    const sent = acceptCreate(() =>
      refuse
        ? problem(400, 'VALIDATION_FAILED', 'One or more values are not valid.', {
            pickupAt: ['The branch is closed then.'],
            'lines[0].quantity': ['Use 1 to 20.'],
          })
        : HttpResponse.json(quoteOrder, { status: 201 }),
    );
    const confirmed = acceptConfirm(() => HttpResponse.error());
    const { user } = renderApp('/orders/new');
    await fillNewOrder(user);
    await screen.findByText('Units held for this order until 8:15 am');

    await user.click(screen.getByRole('button', { name: 'Confirm order' }));

    expect(await screen.findByText('The order was not saved.')).toBeInTheDocument();
    expect(screen.getByText('Pickup: The branch is closed then.')).toBeInTheDocument();
    expect(screen.getByText('Line 1: Use 1 to 20.')).toBeInTheDocument();

    // The order is created; confirming it does not get through, so trying again only confirms.
    refuse = false;
    await user.click(screen.getByRole('button', { name: 'Confirm order' }));
    expect(await screen.findByText('The server cannot be reached.')).toBeInTheDocument();
    expect(screen.queryByText('The order was not saved.')).not.toBeInTheDocument();
    await waitFor(() =>
      expect(screen.getByRole('button', { name: 'Confirm order' })).toBeEnabled(),
    );
    const firstKey = confirmed.key;
    await user.click(screen.getByRole('button', { name: 'Confirm order' }));
    await waitFor(() => expect(confirmed.count).toBe(2));
    expect(confirmed.key).toBe(firstKey);
    expect(sent.count).toBe(2);
  });
});
