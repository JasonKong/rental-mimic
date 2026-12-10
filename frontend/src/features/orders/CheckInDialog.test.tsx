import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { OrderResponse } from '../../api/model';
import { aucklandStaff } from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { problem, server, signedInAs } from '../../test/server';
import {
  nzd,
  onRentOrder,
  partlyReturnedOrder,
  reservedEvents,
  returnedOrder,
  owingSettlement,
} from './orderTestData';

const path = `/orders/${onRentOrder.id}`;

function serveOrder(order: OrderResponse = onRentOrder) {
  const current = { order };
  server.use(
    signedInAs(aucklandStaff),
    http.get(`/api/orders/${onRentOrder.id}`, () => HttpResponse.json(current.order)),
    http.get(`/api/orders/${onRentOrder.id}/events`, () => HttpResponse.json(reservedEvents)),
    http.get(`/api/orders/${onRentOrder.id}/reminders`, () =>
      HttpResponse.json({ branchRemindersEnabled: true, customerHasEmail: true, sent: [] }),
    ),
    http.get(`/api/orders/${onRentOrder.id}/settlement`, () => HttpResponse.json(owingSettlement)),
    http.get(`/api/orders/${onRentOrder.id}/repairs`, () => HttpResponse.json([])),
  );
  return current;
}

/** POST /api/orders/500/check-in records what it is sent and answers with `answer`. */
function acceptCheckIn(
  answer: () => Response = () =>
    HttpResponse.json({ ...returnedOrder, total: nzd('689.70'), version: 'AAAAAAAAG9M=' }),
) {
  const sent: { body?: unknown; ifMatch?: string | null; key?: string | null; count: number } = {
    count: 0,
  };
  server.use(
    http.post(`/api/orders/${onRentOrder.id}/check-in`, async ({ request }) => {
      sent.count += 1;
      sent.ifMatch = request.headers.get('If-Match');
      sent.key = request.headers.get('Idempotency-Key');
      sent.body = await request.json();
      return answer();
    }),
  );
  return sent;
}

const unit = (tag: string) =>
  within(screen.getByRole('group', { name: `${tag} EXC-17 Mini excavator` }));
const dialog = () => within(screen.getByRole('dialog'));

describe('check-in dialog', () => {
  it('opens from the order page', async () => {
    serveOrder();
    const { router, user } = renderApp(path);

    await user.click(await screen.findByRole('button', { name: 'Check in' }));

    expect(await screen.findByText('Check in order AKL01-000123')).toBeInTheDocument();
    expect(router.state.location.pathname).toBe(`${path}/check-in`);
  });

  it('checks every unit in as good unless told otherwise', async () => {
    serveOrder();
    const sent = acceptCheckIn();
    const { router, user } = renderApp(`${path}/check-in`);
    await screen.findByText('Check in order AKL01-000123');

    expect(unit('EXC-0001').getByRole('radio', { name: 'Good' })).toBeChecked();
    expect(unit('EXC-0002').getByRole('radio', { name: 'Good' })).toBeChecked();
    await user.click(dialog().getByRole('button', { name: 'Check in' }));

    expect(await screen.findByText('Order AKL01-000123 checked in.')).toBeInTheDocument();
    expect(
      screen.getByText('The total for the time it was out is NZD 689.70.'),
    ).toBeInTheDocument();
    expect(sent.body).toEqual({
      units: [
        { assetId: 70, condition: 'Good', note: null },
        { assetId: 71, condition: 'Good', note: null },
      ],
    });
    expect(sent.ifMatch).toBe(`"${onRentOrder.version}"`);
    expect(sent.key).toMatch(/^[0-9a-f-]{36}$/);
    await waitFor(() => expect(router.state.location.pathname).toBe(path));
    expect(screen.getByText('Returned', { selector: '.ant-tag' })).toBeInTheDocument();
  });

  it('needs a note for a damaged unit, and says it goes for repair', async () => {
    serveOrder();
    const sent = acceptCheckIn();
    const { user } = renderApp(`${path}/check-in`);
    await screen.findByText('Check in order AKL01-000123');

    await user.click(unit('EXC-0002').getByRole('radio', { name: 'Damaged' }));
    expect(
      dialog().getByText(
        'Damaged units are sent for repair and cannot go out until they are back in service.',
      ),
    ).toBeInTheDocument();
    await user.click(dialog().getByRole('button', { name: 'Check in' }));

    expect(await unit('EXC-0002').findByText('Describe the damage.')).toBeInTheDocument();
    expect(sent.count).toBe(0);

    await user.type(unit('EXC-0002').getByLabelText('What is damaged'), ' Cracked side mirror ');
    await user.type(unit('EXC-0001').getByLabelText('Note (optional)'), 'Muddy');
    await user.click(dialog().getByRole('button', { name: 'Check in' }));

    expect(await screen.findByText('Order AKL01-000123 checked in.')).toBeInTheDocument();
    expect(sent.body).toEqual({
      units: [
        { assetId: 70, condition: 'Good', note: 'Muddy' },
        { assetId: 71, condition: 'Damaged', note: 'Cracked side mirror' },
      ],
    });
  });

  it('shows the API’s field errors on their units', async () => {
    serveOrder();
    acceptCheckIn(() =>
      problem(400, 'VALIDATION_FAILED', 'One or more values are not valid.', {
        'units[0].note': ['Use up to 200 characters.'],
        'units[1].assetId': ['EXC-0002 is already back.'],
      }),
    );
    const { user } = renderApp(`${path}/check-in`);
    await screen.findByText('Check in order AKL01-000123');

    await user.click(dialog().getByRole('button', { name: 'Check in' }));

    expect(await unit('EXC-0001').findByText('Use up to 200 characters.')).toBeInTheDocument();
    expect(dialog().getByText('Some units were not accepted.')).toBeInTheDocument();
    expect(dialog().getByText('EXC-0002 is already back.')).toBeInTheDocument();
  });

  it('sends only the units ticked as back, and says how many are still out', async () => {
    serveOrder();
    const sent = acceptCheckIn(() => HttpResponse.json(partlyReturnedOrder));
    const { user } = renderApp(`${path}/check-in`);
    await screen.findByText('Check in order AKL01-000123');

    expect(unit('EXC-0001').getByRole('checkbox', { name: 'Came back' })).toBeChecked();
    expect(unit('EXC-0002').getByRole('checkbox', { name: 'Came back' })).toBeChecked();
    await user.click(unit('EXC-0002').getByRole('radio', { name: 'Damaged' }));
    await user.click(unit('EXC-0002').getByRole('checkbox', { name: 'Came back' }));

    expect(unit('EXC-0002').queryByRole('radio', { name: 'Damaged' })).not.toBeInTheDocument();
    expect(
      dialog().queryByText(
        'Damaged units are sent for repair and cannot go out until they are back in service.',
      ),
    ).not.toBeInTheDocument();
    await user.click(dialog().getByRole('button', { name: 'Check in' }));

    expect(await screen.findByText('Units of order AKL01-000123 checked in.')).toBeInTheDocument();
    expect(
      screen.getByText('1 unit is still out. The total so far is NZD 845.25.'),
    ).toBeInTheDocument();
    expect(sent.body).toEqual({ units: [{ assetId: 70, condition: 'Good', note: null }] });
  });

  it('needs at least one unit ticked', async () => {
    serveOrder();
    const sent = acceptCheckIn();
    const { user } = renderApp(`${path}/check-in`);
    await screen.findByText('Check in order AKL01-000123');

    await user.click(unit('EXC-0001').getByRole('checkbox', { name: 'Came back' }));
    await user.click(unit('EXC-0002').getByRole('checkbox', { name: 'Came back' }));

    expect(dialog().getByText('Tick at least one unit that came back.')).toBeInTheDocument();
    expect(dialog().getByRole('button', { name: 'Check in' })).toBeDisabled();
    expect(sent.count).toBe(0);
  });

  it('lists only the units still out, and puts the API’s errors on them', async () => {
    serveOrder(partlyReturnedOrder);
    const sent = acceptCheckIn(() =>
      problem(400, 'VALIDATION_FAILED', 'One or more values are not valid.', {
        'units[0].note': ['Use up to 200 characters.'],
      }),
    );
    const { user } = renderApp(`${path}/check-in`);
    await screen.findByText('Check in order AKL01-000123');

    expect(
      screen.queryByRole('group', { name: 'EXC-0001 EXC-17 Mini excavator' }),
    ).not.toBeInTheDocument();
    await user.click(dialog().getByRole('button', { name: 'Check in' }));

    expect(await unit('EXC-0002').findByText('Use up to 200 characters.')).toBeInTheDocument();
    expect(sent.body).toEqual({ units: [{ assetId: 71, condition: 'Good', note: null }] });
    expect(sent.ifMatch).toBe(`"${partlyReturnedOrder.version}"`);
  });

  it('shows a refusal in the dialog', async () => {
    serveOrder();
    acceptCheckIn(() => problem(409, 'INVALID_TRANSITION', 'Check in after the check-out time.'));
    const { user } = renderApp(`${path}/check-in`);
    await screen.findByText('Check in order AKL01-000123');

    await user.click(dialog().getByRole('button', { name: 'Check in' }));

    expect(await dialog().findByText('Check in after the check-out time.')).toBeInTheDocument();
  });

  it('closes and loads the order again when someone else changed it', async () => {
    const current = serveOrder();
    acceptCheckIn(() => {
      current.order = {
        ...onRentOrder,
        notes: 'Changed by someone else.',
        version: 'AAAAAAAAG9N=',
      };
      return problem(412, 'STALE_VERSION', 'The order has changed since it was loaded.');
    });
    const { router, user } = renderApp(`${path}/check-in`);
    await screen.findByText('Check in order AKL01-000123');

    await user.click(dialog().getByRole('button', { name: 'Check in' }));

    expect(await screen.findByText('Someone else changed this order.')).toBeInTheDocument();
    expect(await screen.findByText('Changed by someone else.')).toBeInTheDocument();
    await waitFor(() => expect(router.state.location.pathname).toBe(path));
  });
});
