import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { OrderDepositResponse, OrderResponse } from '../../api/model';
import { aucklandStaff } from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { problem, server, signedInAs } from '../../test/server';
import {
  nzd,
  owingSettlement,
  partlyReturnedOrder,
  quoteOrder,
  reservedEvents,
  reservedOrder,
  returnedOrder,
} from './orderTestData';

const path = `/orders/${reservedOrder.id}`;

/** GET /api/orders/500 answers with whatever `current` holds at the time, and counts the reads. */
function serveOrder(order: OrderResponse = reservedOrder) {
  const current = { order, reads: 0 };
  server.use(
    signedInAs(aucklandStaff),
    http.get(`/api/orders/${reservedOrder.id}`, () => {
      current.reads += 1;
      return HttpResponse.json(current.order);
    }),
    http.get(`/api/orders/${reservedOrder.id}/events`, () => HttpResponse.json(reservedEvents)),
    http.get(`/api/orders/${reservedOrder.id}/reminders`, () =>
      HttpResponse.json({ branchRemindersEnabled: true, customerHasEmail: true, sent: [] }),
    ),
    http.get(`/api/orders/${reservedOrder.id}/settlement`, () =>
      HttpResponse.json({ ...owingSettlement, balance: nzd('0.00') }),
    ),
    http.get(`/api/orders/${reservedOrder.id}/repairs`, () => HttpResponse.json([])),
  );
  return current;
}

/** POST /api/orders/500/<action> records what it is sent and answers with `next`. */
function acceptAction(action: string, next: OrderResponse) {
  const sent: { body?: unknown; ifMatch?: string | null; key?: string | null } = {};
  server.use(
    http.post(`/api/orders/${reservedOrder.id}/${action}`, async ({ request }) => {
      sent.ifMatch = request.headers.get('If-Match');
      sent.key = request.headers.get('Idempotency-Key');
      const text = await request.text();
      sent.body = text === '' ? undefined : JSON.parse(text);
      return HttpResponse.json(next);
    }),
  );
  return sent;
}

const section = (name: string) => within(screen.getByRole('region', { name }));

const paidDeposit: OrderDepositResponse = {
  amount: nzd('50.00'),
  status: 'Paid',
  provider: 'Fake',
  payBy: '2027-03-01T22:30:00+13:00',
  paidAt: '2027-03-01T22:04:00+13:00',
  refundedAt: null,
  changedAt: '2027-03-01T22:04:00+13:00',
  refundAttempts: 0,
  nextRefundAt: null,
  lastError: null,
  payAtBranch: nzd('571.00'),
};

/** GET /api/orders/500/deposit answers with the deposit, or 404 when there is none. */
function serveDeposit(deposit: OrderDepositResponse | null) {
  server.use(
    http.get(`/api/orders/${reservedOrder.id}/deposit`, () =>
      deposit === null
        ? problem(404, 'NOT_FOUND', 'The deposit was not found.')
        : HttpResponse.json(deposit),
    ),
  );
}
const actions = () => within(screen.getByRole('group', { name: 'Order actions' }));

const actionLabels = ['Edit', 'Confirm', 'Check out', 'Check in', 'Close', 'Cancel order'];

describe('order reminders', () => {
  it('lists the reminders that were sent, in the branch time', async () => {
    serveOrder();
    server.use(
      http.get(`/api/orders/${reservedOrder.id}/reminders`, () =>
        HttpResponse.json({
          branchRemindersEnabled: true,
          customerHasEmail: true,
          sent: [{ kind: 'PickupTomorrow', sentAt: '2027-03-01T08:00:00+13:00' }],
        }),
      ),
    );
    renderApp(path);

    const reminders = await screen.findByRole('region', { name: 'Reminders' });

    expect(
      await within(reminders).findByText(/Pickup reminder sent Mon 1 Mar 2027, 8:00 am/),
    ).toBeInTheDocument();
  });

  it('says why none is sent: the branch has them off, or the customer has no email', async () => {
    serveOrder();
    server.use(
      http.get(`/api/orders/${reservedOrder.id}/reminders`, () =>
        HttpResponse.json({ branchRemindersEnabled: false, customerHasEmail: false, sent: [] }),
      ),
    );
    renderApp(path);

    const reminders = await screen.findByRole('region', { name: 'Reminders' });

    expect(
      await within(reminders).findByText('This branch does not send reminders.'),
    ).toBeInTheDocument();
    expect(within(reminders).getByText('No reminder has been sent.')).toBeInTheDocument();
  });

  it('says a customer with no email gets no reminders', async () => {
    serveOrder();
    server.use(
      http.get(`/api/orders/${reservedOrder.id}/reminders`, () =>
        HttpResponse.json({ branchRemindersEnabled: true, customerHasEmail: false, sent: [] }),
      ),
    );
    renderApp(path);

    expect(
      await screen.findByText('The customer has no email address, so no reminders are sent.'),
    ).toBeInTheDocument();
  });
});

describe('order page', () => {
  it("tags an order placed online, and shows the customer's login in its history", async () => {
    serveOrder({ ...reservedOrder, source: 'Online' });
    serveDeposit(paidDeposit);
    server.use(
      http.get(`/api/orders/${reservedOrder.id}/events`, () =>
        HttpResponse.json(
          reservedEvents.map((event) => ({ ...event, byName: 'Ana Lee', byCustomer: true })),
        ),
      ),
    );

    renderApp(path);

    expect(await screen.findByText('Online', { selector: '.ant-tag' })).toBeInTheDocument();
    expect(await section('History').findAllByText('by Online customer (Ana Lee)')).toHaveLength(2);
  });
  it("shows an online order's deposit: the amount, its status since when, and what is left for the branch", async () => {
    serveOrder({ ...reservedOrder, source: 'Online' });
    serveDeposit(paidDeposit);

    renderApp(path);

    const deposit = await screen.findByRole('region', { name: 'Deposit' });
    expect(await within(deposit).findByText('NZD 50.00')).toBeInTheDocument();
    expect(within(deposit).getByText('Paid', { selector: '.ant-tag' })).toBeInTheDocument();
    expect(within(deposit).getByText('NZD 571.00')).toBeInTheDocument();
    expect(within(deposit).getByText('Test provider: no money moves')).toBeInTheDocument();
    expect(within(deposit).queryByRole('alert')).not.toBeInTheDocument();
  });

  it('shows a refund that failed for staff to sort out, and a refund still being tried', async () => {
    serveOrder({ ...reservedOrder, source: 'Online', status: 'Cancelled' });
    serveDeposit({
      ...paidDeposit,
      status: 'RefundFailed',
      refundAttempts: 10,
      lastError: 'Stripe answered 400: charge_disputed. The charge is disputed.',
    });

    renderApp(path);

    await screen.findByRole('region', { name: 'Deposit' });
    const alert = await section('Deposit').findByRole('alert');
    expect(alert).toHaveTextContent('The refund failed');
    expect(alert).toHaveTextContent('It was tried 10 times. Stripe answered 400: charge_disputed.');
    expect(
      section('Deposit').getByText('Refund failed', { selector: '.ant-tag' }),
    ).toBeInTheDocument();
  });

  it('says how often a refund still being tried has failed, and when it is tried next', async () => {
    serveOrder({ ...reservedOrder, source: 'Online', status: 'Cancelled' });
    serveDeposit({
      ...paidDeposit,
      status: 'Refunding',
      refundAttempts: 2,
      nextRefundAt: '2027-03-01T22:10:00+13:00',
      lastError: 'The provider cannot be reached.',
    });

    renderApp(path);

    await screen.findByRole('region', { name: 'Deposit' });
    expect(
      await section('Deposit').findByText(
        /^Failed 2 times; tried again .+\. The provider cannot be reached\.$/,
      ),
    ).toBeInTheDocument();
  });

  it('says an online order placed before deposits began has none', async () => {
    serveOrder({ ...reservedOrder, source: 'Online' });
    serveDeposit(null);

    renderApp(path);

    await screen.findByRole('region', { name: 'Deposit' });
    expect(
      await section('Deposit').findByText(
        /No deposit: this order was placed before online orders took one\./,
      ),
    ).toBeInTheDocument();
  });

  it('has no deposit section for an order staff made', async () => {
    serveOrder();

    renderApp(path);

    expect(await screen.findByRole('region', { name: 'History' })).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Deposit' })).not.toBeInTheDocument();
  });

  it('shows the header, the lines with their working, the units, the totals and the history', async () => {
    serveOrder();

    renderApp(path);

    expect(await screen.findByRole('heading', { name: 'Order AKL01-000123' })).toBeInTheDocument();
    expect(screen.getByText('Reserved', { selector: '.ant-tag' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'CUS-00042 Harbour Builders Ltd' })).toHaveAttribute(
      'href',
      '/customers/42',
    );
    expect(screen.getByText(', 12.5% discount')).toBeInTheDocument();
    expect(screen.getByText('AKL01 Auckland')).toBeInTheDocument();
    expect(screen.getByText('Tue 2 Mar 2027, 8:00 am')).toBeInTheDocument();
    expect(screen.getByText('Thu 4 Mar 2027, 5:00 pm')).toBeInTheDocument();
    expect(screen.getByText('North 2026, from 1 Jan 2026')).toBeInTheDocument();
    expect(screen.getByText('Deliver to the site gate before 09:00.')).toBeInTheDocument();
    expect(screen.queryByText('Quote valid until')).not.toBeInTheDocument();
    expect(screen.queryByText('Actual pickup')).not.toBeInTheDocument();

    expect(
      section('Lines').getByRole('cell', { name: 'EXC-17 Mini excavator' }),
    ).toBeInTheDocument();
    expect(section('Lines').getByRole('cell', { name: '3 days' })).toBeInTheDocument();
    expect(section('Lines').getByRole('cell', { name: '3 × days at 168.00' })).toBeInTheDocument();
    expect(section('Lines').getByRole('cell', { name: '882.00' })).toBeInTheDocument();

    expect(section('Units').getByRole('link', { name: 'EXC-0001' })).toHaveAttribute(
      'href',
      '/assets/70',
    );
    expect(section('Units').getByRole('link', { name: 'EXC-0002' })).toBeInTheDocument();
    expect(section('Units').getAllByText('In service')).toHaveLength(2);

    expect(section('Totals').getByText('Tax at 15%')).toBeInTheDocument();
    expect(section('Totals').getByText('NZD 132.30')).toBeInTheDocument();
    expect(section('Totals').getByText('NZD 1014.30')).toBeInTheDocument();

    const history = section('History');
    expect(await history.findByText('Created as a quote')).toBeInTheDocument();
    expect(history.getByText('Confirmed')).toBeInTheDocument();
    expect(history.getAllByText('by Sam Staff')).toHaveLength(2);
    expect(history.getByText('Thu 25 Feb 2027, 10:15 am')).toBeInTheDocument();
    expect(history.getByText('Units EXC-0001, EXC-0002')).toBeInTheDocument();
    expect(history.getAllByText('Total NZD 1014.30')).toHaveLength(2);
  });

  it('shows a returned order with its actual times and how each unit came back', async () => {
    serveOrder(returnedOrder);

    renderApp(path);

    expect(await screen.findByText('Actual pickup')).toBeInTheDocument();
    expect(screen.getByText('Actual return')).toBeInTheDocument();
    expect(screen.getAllByText('Tue 2 Mar 2027, 8:20 am')).toHaveLength(3);
    expect(screen.getAllByText('Thu 4 Mar 2027, 3:45 pm')).toHaveLength(3);
    const units = section('Units');
    expect(units.getByText('Good')).toBeInTheDocument();
    expect(units.getByText('Damaged')).toBeInTheDocument();
    expect(units.getByText('Cracked side mirror')).toBeInTheDocument();
    expect(units.getByText('Under repair')).toBeInTheDocument();
  });

  it("lists the repairs the check-in opened, each linking to the branch's repairs", async () => {
    serveOrder(returnedOrder);
    server.use(
      http.get(`/api/orders/${reservedOrder.id}/repairs`, () =>
        HttpResponse.json([
          {
            id: 7,
            assetId: 1,
            assetTag: 'EXC-0001',
            productId: 5,
            productName: 'Mini excavator',
            branchId: 10,
            orderId: reservedOrder.id,
            description: 'Cracked side mirror',
            openedAt: '2027-03-04T15:45:00+13:00',
            openedByName: 'Sam Staff',
            status: 'Open',
            outcome: null,
            cost: null,
            currency: 'NZD',
            closedAt: null,
            closedByName: null,
            closingNote: null,
            daysOpen: 0,
            version: 'AAAAAAAAB9E=',
          },
        ]),
      ),
    );

    renderApp(path);

    const repairs = within(await screen.findByRole('region', { name: 'Repairs' }));
    expect(repairs.getByText(/EXC-0001: Cracked side mirror/)).toBeInTheDocument();
    expect(repairs.getByRole('link', { name: 'Under repair' })).toHaveAttribute(
      'href',
      '/branches/10?tab=repairs',
    );
  });

  it('has no repairs section when the check-in opened none', async () => {
    serveOrder(returnedOrder);

    renderApp(path);

    await screen.findByText('Actual pickup');
    expect(screen.queryByRole('region', { name: 'Repairs' })).toBeNull();
  });

  it('shows the units still out and the parts of a line returned at different times', async () => {
    serveOrder(partlyReturnedOrder);

    renderApp(path);

    const parts = within(await screen.findByRole('region', { name: 'Priced in parts' }));
    expect(
      parts.getByText('The total is provisional until the last unit is back.', { exact: false }),
    ).toBeInTheDocument();
    const rows = parts.getAllByRole('row').slice(1);
    expect(rows).toHaveLength(2);
    expect(within(rows[0]!).getByText('EXC-0001')).toBeInTheDocument();
    expect(within(rows[0]!).getByText('Wed 3 Mar 2027, 12:00 pm')).toBeInTheDocument();
    expect(within(rows[0]!).getByText('2 days')).toBeInTheDocument();
    expect(within(rows[0]!).getAllByText('336.00', { selector: 'td' })).toHaveLength(2);
    expect(within(rows[1]!).getByText('EXC-0002')).toBeInTheDocument();
    expect(within(rows[1]!).getByText('Still out')).toBeInTheDocument();
    expect(within(rows[1]!).getAllByText('504.00', { selector: 'td' })).toHaveLength(2);
    const units = section('Units');
    expect(units.getByText('Wed 3 Mar 2027, 12:00 pm')).toBeInTheDocument();
    expect(units.getByText('Still out')).toBeInTheDocument();
  });

  it('shows no parts for a line whose units came back together', async () => {
    serveOrder(returnedOrder);

    renderApp(path);

    expect(await screen.findByText('Actual return')).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Priced in parts' })).not.toBeInTheDocument();
    expect(section('Units').queryByText('Still out')).not.toBeInTheDocument();
  });

  it("names each line's list, a line's own rates and the long-term rate that applied", async () => {
    const [line] = reservedOrder.lines;
    serveOrder({
      ...reservedOrder,
      lines: [
        {
          ...line!,
          priceList: { id: 9, name: 'Harbour 2026', validFrom: '2026-01-01', customerId: 42 },
          rate: 'LongTerm',
          units: [
            { unit: 'LongTermMonth', count: 3, rate: nzd('1500.00'), amount: nzd('4500.00') },
          ],
          discount: nzd('0.00'),
        },
      ],
    });
    renderApp(path);

    const link = await screen.findByRole('link', { name: 'Harbour 2026' });
    const row = link.closest('tr');
    if (row === null) {
      throw new Error('No row for the line.');
    }

    expect(within(row).getByText('Own rates')).toBeInTheDocument();
    expect(within(row).getByText('Long-term rate')).toBeInTheDocument();
    expect(within(row).getByText('3 × long-term months at 1500.00')).toBeInTheDocument();
    expect(within(row).getByText("None on the customer's own rates")).toBeInTheDocument();
    expect(screen.getByText('North 2026, from 1 Jan 2026')).toBeInTheDocument();
  });

  it('says when an order on rent is overdue', async () => {
    serveOrder({
      ...returnedOrder,
      status: 'OnRent',
      returnAt: '2020-01-31T17:00:00+13:00',
      actualReturnAt: null,
      allowedActions: ['CheckIn'],
    });

    renderApp(path);

    expect(await screen.findByText('Overdue', { selector: '.ant-tag' })).toBeInTheDocument();
    expect(screen.getByText('On rent', { selector: '.ant-tag' })).toBeInTheDocument();
  });

  it('shows a quote with how long it is valid, and no units yet', async () => {
    serveOrder({ ...quoteOrder, quoteValidUntil: '2020-01-31' });

    renderApp(path);

    expect(await screen.findByText('Quote valid until')).toBeInTheDocument();
    expect(screen.getByText('31 Jan 2020')).toBeInTheDocument();
    expect(screen.getByText('Expired: edit it to price it again')).toBeInTheDocument();
    expect(
      section('Units').getByText('Units are assigned when the quote is confirmed.'),
    ).toBeInTheDocument();
  });

  it.each<[OrderResponse['status'], OrderResponse['allowedActions'], string[]]>([
    ['Quote', ['Edit', 'Confirm', 'Cancel'], ['Edit', 'Confirm', 'Cancel order']],
    ['Reserved', ['Edit', 'CheckOut', 'Cancel'], ['Edit', 'Check out', 'Cancel order']],
    ['OnRent', ['CheckIn'], ['Check in']],
    ['Returned', ['Close'], ['Close']],
    ['Closed', [], []],
    ['Cancelled', [], []],
  ])('shows the buttons the API allows for a %s order', async (status, allowedActions, shown) => {
    serveOrder({ ...reservedOrder, status, allowedActions });

    renderApp(path);

    await screen.findByRole('heading', { name: 'Order AKL01-000123' });
    for (const label of actionLabels) {
      if (shown.includes(label)) {
        expect(actions().getByRole('button', { name: label })).toBeEnabled();
      } else {
        expect(actions().queryByRole('button', { name: label })).not.toBeInTheDocument();
      }
    }
  });

  it('opens the forms for edit, check out and check in', async () => {
    serveOrder({ ...reservedOrder, allowedActions: ['Edit', 'CheckOut', 'CheckIn'] });

    renderApp(path);

    expect((await screen.findByRole('button', { name: 'Edit' })).closest('a')).toHaveAttribute(
      'href',
      `${path}/edit`,
    );
    expect(screen.getByRole('button', { name: 'Check out' }).closest('a')).toHaveAttribute(
      'href',
      `${path}/check-out`,
    );
    expect(screen.getByRole('button', { name: 'Check in' }).closest('a')).toHaveAttribute(
      'href',
      `${path}/check-in`,
    );
  });

  it('confirms a quote with the version that was loaded and a fresh idempotency key', async () => {
    serveOrder(quoteOrder);
    const sent = acceptAction('confirm', { ...reservedOrder, version: 'AAAAAAAAG9I=' });
    const { user } = renderApp(path);

    await user.click(await screen.findByRole('button', { name: 'Confirm' }));

    expect(await screen.findByText('Order AKL01-000123 confirmed.')).toBeInTheDocument();
    expect(sent).toMatchObject({ ifMatch: `"${quoteOrder.version}"`, body: {} });
    expect(sent.key).toMatch(/^[0-9a-f-]{36}$/);
    expect(screen.getByText('Reserved', { selector: '.ant-tag' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Check out' })).toBeInTheDocument();
  });

  it('cancels with an optional reason', async () => {
    serveOrder();
    const sent = acceptAction('cancel', {
      ...reservedOrder,
      status: 'Cancelled',
      allowedActions: [],
    });
    const { user } = renderApp(path);

    await user.click(await screen.findByRole('button', { name: 'Cancel order' }));
    const dialog = within(await screen.findByRole('dialog'));
    expect(dialog.getByText('Its units are released for other orders.')).toBeInTheDocument();
    await user.type(dialog.getByLabelText('Reason (optional)'), '  Customer postponed the job ');
    await user.click(dialog.getByRole('button', { name: 'Cancel order' }));

    expect(await screen.findByText('Order AKL01-000123 cancelled.')).toBeInTheDocument();
    expect(sent).toMatchObject({
      ifMatch: `"${reservedOrder.version}"`,
      body: { reason: 'Customer postponed the job' },
    });
    expect(screen.getByText('Cancelled', { selector: '.ant-tag' })).toBeInTheDocument();
    expect(
      screen.getByText('These units were released when the order was cancelled.'),
    ).toBeInTheDocument();
  });

  it('closes a returned order whose balance is settled, with no body', async () => {
    serveOrder(returnedOrder);
    const sent = acceptAction('close', { ...returnedOrder, status: 'Closed', allowedActions: [] });
    const { user } = renderApp(path);

    await screen.findByRole('heading', { name: 'Order AKL01-000123' });
    await user.click(actions().getByRole('button', { name: 'Close' }));
    await user.click(await screen.findByRole('button', { name: 'Close and invoice' }));

    expect(await screen.findByText('Order AKL01-000123 closed.')).toBeInTheDocument();
    expect(sent).toMatchObject({ ifMatch: `"${returnedOrder.version}"`, body: undefined });
    expect(screen.getByText('Closed', { selector: '.ant-tag' })).toBeInTheDocument();
    expect(actions().queryByRole('button')).not.toBeInTheDocument();
  });

  it('will not close an order that still owes money unless a manager writes it off with a reason', async () => {
    serveOrder(returnedOrder);
    server.use(
      http.get(`/api/orders/${reservedOrder.id}/settlement`, () =>
        HttpResponse.json({ ...owingSettlement, canWriteOff: true }),
      ),
    );
    const sent = acceptAction('close', { ...returnedOrder, status: 'Closed', allowedActions: [] });
    const { user } = renderApp(path);

    await screen.findByRole('heading', { name: 'Order AKL01-000123' });
    await user.click(actions().getByRole('button', { name: 'Close' }));
    expect(await screen.findByText('The customer still owes NZD 621.00')).toBeInTheDocument();
    await user.type(screen.getByLabelText('Reason for the write-off'), 'Customer in hardship');
    await user.click(screen.getByRole('button', { name: 'Write off and close' }));

    expect(await screen.findByText('Order AKL01-000123 closed.')).toBeInTheDocument();
    expect(sent.body).toEqual({ writeOff: { reason: 'Customer in hardship' } });
  });

  it('only lets staff who may not write off take the payment first', async () => {
    serveOrder(returnedOrder);
    server.use(
      http.get(`/api/orders/${reservedOrder.id}/settlement`, () =>
        HttpResponse.json(owingSettlement),
      ),
    );
    const { user } = renderApp(path);

    await screen.findByRole('heading', { name: 'Order AKL01-000123' });
    await user.click(actions().getByRole('button', { name: 'Close' }));

    expect(
      await screen.findByText(/Only a region manager or an admin can write it off/),
    ).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Write off and close' })).toBeDisabled();
  });

  it("shows a returned order's money, and takes a payment for the balance", async () => {
    serveOrder(returnedOrder);
    server.use(
      http.get(`/api/orders/${reservedOrder.id}/settlement`, () =>
        HttpResponse.json(owingSettlement),
      ),
    );
    const sent: { body?: unknown; ifMatch?: string | null } = {};
    server.use(
      http.post(`/api/orders/${reservedOrder.id}/payments`, async ({ request }) => {
        sent.ifMatch = request.headers.get('If-Match');
        sent.body = await request.json();
        return HttpResponse.json({
          ...owingSettlement,
          balance: nzd('0.00'),
          taken: nzd('621.00'),
        });
      }),
    );
    const { user } = renderApp(path);

    const money = await screen.findByRole('region', { name: 'Settlement' });
    expect(await within(money).findByText('The customer owes NZD 621.00')).toBeInTheDocument();
    await user.click(within(money).getByRole('button', { name: 'Take payment' }));
    await user.click(await screen.findByRole('button', { name: 'Record payment' }));

    expect(await screen.findByText('Payment recorded on order AKL01-000123.')).toBeInTheDocument();
    expect(sent).toMatchObject({
      ifMatch: '"v1"',
      body: { kind: 'Payment', method: 'Card', amount: 621 },
    });
  });

  it('offers a refund when the branch owes the customer', async () => {
    serveOrder(returnedOrder);
    server.use(
      http.get(`/api/orders/${reservedOrder.id}/settlement`, () =>
        HttpResponse.json({ ...owingSettlement, balance: nzd('-50.00') }),
      ),
    );
    renderApp(path);

    const money = await screen.findByRole('region', { name: 'Settlement' });
    expect(
      await within(money).findByText('The branch owes the customer NZD 50.00'),
    ).toBeInTheDocument();
    expect(within(money).getByRole('button', { name: 'Give refund' })).toBeInTheDocument();
    expect(within(money).queryByRole('button', { name: 'Take payment' })).not.toBeInTheDocument();
  });

  it('returns money the branch owes to the card of the online deposit', async () => {
    serveOrder({ ...returnedOrder, status: 'Closed', allowedActions: [] });
    let sent: unknown;
    server.use(
      http.get(`/api/orders/${reservedOrder.id}/settlement`, () =>
        HttpResponse.json({
          ...owingSettlement,
          status: 'Closed',
          balance: nzd('-50.00'),
          invoiceNumber: 'AKL-INV-000007',
          deposit: {
            amount: nzd('200.00'),
            status: 'Paid',
            returnedToCard: nzd('0.00'),
            returnable: nzd('50.00'),
          },
        }),
      ),
      http.post(`/api/orders/${reservedOrder.id}/card-returns`, async ({ request }) => {
        sent = await request.json();
        return HttpResponse.json({ ...owingSettlement, status: 'Closed', balance: nzd('0.00') });
      }),
    );
    const { user } = renderApp(`/orders/${reservedOrder.id}`);

    const money = await screen.findByRole('region', { name: 'Settlement' });
    await user.click(await within(money).findByRole('button', { name: 'Return to card' }));
    const dialog = await screen.findByRole('dialog');
    await user.click(within(dialog).getByRole('button', { name: 'Return to card' }));

    expect(
      await screen.findByText('Money returned to the card for order AKL01-000123.'),
    ).toBeInTheDocument();
    expect(sent).toEqual({ amount: 50 });
  });

  it("links a closed order's invoice", async () => {
    serveOrder({ ...returnedOrder, status: 'Closed', allowedActions: [] });
    server.use(
      http.get(`/api/orders/${reservedOrder.id}/settlement`, () =>
        HttpResponse.json({
          ...owingSettlement,
          status: 'Closed',
          invoiceNumber: 'AKL-INV-000007',
        }),
      ),
    );
    renderApp(path);

    const link = await screen.findByRole('link', { name: 'AKL-INV-000007' });
    expect(link).toHaveAttribute('href', `/orders/${reservedOrder.id}/invoice`);
  });

  it('offers only a refund on a closed order that a credit note left owing', async () => {
    serveOrder({ ...returnedOrder, status: 'Closed', allowedActions: [] });
    server.use(
      http.get(`/api/orders/${reservedOrder.id}/settlement`, () =>
        HttpResponse.json({
          ...owingSettlement,
          status: 'Closed',
          invoiceNumber: 'AKL-INV-000007',
          credited: nzd('115.00'),
          balance: nzd('-115.00'),
        }),
      ),
    );
    renderApp(path);

    const money = await screen.findByRole('region', { name: 'Settlement' });
    expect(await within(money).findByText('NZD 115.00')).toBeInTheDocument();
    expect(within(money).getByRole('button', { name: 'Give refund' })).toBeInTheDocument();
    expect(within(money).queryByRole('button', { name: 'Take payment' })).not.toBeInTheDocument();
  });

  it('loads the order again when someone else changed it first', async () => {
    const current = serveOrder(quoteOrder);
    server.use(
      http.post(`/api/orders/${reservedOrder.id}/confirm`, () => {
        current.order = {
          ...quoteOrder,
          notes: 'Changed by someone else.',
          version: 'AAAAAAAAG9J=',
        };
        return problem(412, 'STALE_VERSION', 'The order has changed since it was loaded.');
      }),
    );
    const { user } = renderApp(path);

    await user.click(await screen.findByRole('button', { name: 'Confirm' }));

    expect(await screen.findByText('Someone else changed this order.')).toBeInTheDocument();
    expect(await screen.findByText('Changed by someone else.')).toBeInTheDocument();
  });

  it("shows the API's reason when an action is refused", async () => {
    serveOrder(quoteOrder);
    server.use(
      http.post(`/api/orders/${reservedOrder.id}/confirm`, () =>
        problem(409, 'NOT_AVAILABLE', 'Not enough units are free for this order.'),
      ),
    );
    const { user } = renderApp(path);

    await user.click(await screen.findByRole('button', { name: 'Confirm' }));

    expect(
      await screen.findByText('Not enough units are free for this order.'),
    ).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('button', { name: 'Confirm' })).toBeEnabled());
  });

  it('shows not found for an order out of reach', async () => {
    server.use(
      signedInAs(aucklandStaff),
      http.get('/api/orders/999', () => problem(404, 'NOT_FOUND', 'The order was not found.')),
    );

    renderApp('/orders/999');

    expect(await screen.findByText('Not found')).toBeInTheDocument();
  });
});
