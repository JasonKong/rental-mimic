import { act, screen, waitFor, within } from '@testing-library/react';
import type { UserEvent } from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { OrderResponse } from '../../api/model';
import { aucklandStaff } from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { problem, server, signedInAs } from '../../test/server';
import { onRentOrder, reservedEvents, reservedOrder, owingSettlement } from './orderTestData';

const path = `/orders/${reservedOrder.id}`;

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
      HttpResponse.json(owingSettlement),
    ),
  );
  return current;
}

interface Sent {
  body?: unknown;
  ifMatch?: string | null;
  keys: (string | null)[];
}

/** POST /api/orders/500/check-out records each request and answers with `answer`. */
function acceptCheckOut(answer: () => Response = () => HttpResponse.json(onRentOrder)) {
  const sent: Sent = { keys: [] };
  server.use(
    http.post(`/api/orders/${reservedOrder.id}/check-out`, async ({ request }) => {
      sent.ifMatch = request.headers.get('If-Match');
      sent.keys.push(request.headers.get('Idempotency-Key'));
      sent.body = await request.json();
      return answer();
    }),
  );
  return sent;
}

const unit = (tag: string) =>
  within(screen.getByRole('group', { name: `EXC-17 Mini excavator, allocated ${tag}` }));

async function typeTags(user: UserEvent, first: string, second: string) {
  await user.type(unit('EXC-0001').getByLabelText('Tag'), first);
  await user.type(unit('EXC-0002').getByLabelText('Tag'), second);
}

const dialog = () => within(screen.getByRole('dialog'));

describe('check-out dialog', () => {
  it('opens from the order page and closes back to it', async () => {
    serveOrder();
    const { router, user } = renderApp(path);

    await user.click(await screen.findByRole('button', { name: 'Check out' }));

    expect(await screen.findByText('Check out order AKL01-000123')).toBeInTheDocument();
    expect(router.state.location.pathname).toBe(`${path}/check-out`);

    await user.click(dialog().getByRole('button', { name: 'Cancel' }));

    await waitFor(() => expect(router.state.location.pathname).toBe(path));
    await waitFor(() =>
      expect(screen.queryByText('Check out order AKL01-000123')).not.toBeInTheDocument(),
    );
  });

  it('checks out the units scanned, read in capitals, with the version and a key', async () => {
    serveOrder();
    const sent = acceptCheckOut();
    const { router, user } = renderApp(`${path}/check-out`);
    await screen.findByText('Check out order AKL01-000123');

    await typeTags(user, ' exc-0001{Enter}', 'EXC-0002 ');
    await user.click(dialog().getByRole('button', { name: 'Check out' }));

    expect(await screen.findByText('Order AKL01-000123 checked out.')).toBeInTheDocument();
    expect(sent.body).toEqual({
      units: [
        { assetId: 70, assetTag: 'EXC-0001' },
        { assetId: 71, assetTag: 'EXC-0002' },
      ],
    });
    expect(sent.ifMatch).toBe(`"${reservedOrder.version}"`);
    expect(sent.keys[0]).toMatch(/^[0-9a-f-]{36}$/);
    await waitFor(() => expect(router.state.location.pathname).toBe(path));
    expect(screen.getByText('On rent', { selector: '.ant-tag' })).toBeInTheDocument();
  });

  it('moves to the next box on a scanner Enter and sends the form from the last', async () => {
    serveOrder();
    const sent = acceptCheckOut();
    const { user } = renderApp(`${path}/check-out`);
    await screen.findByText('Check out order AKL01-000123');

    await user.type(unit('EXC-0001').getByLabelText('Tag'), 'EXC-0001{Enter}');
    expect(unit('EXC-0002').getByLabelText('Tag')).toHaveFocus();
    await user.keyboard('EXC-0002{Enter}');

    expect(await screen.findByText('Order AKL01-000123 checked out.')).toBeInTheDocument();
    expect(sent.keys).toHaveLength(1);
  });

  it('swaps in another unit of the product for the one allocated', async () => {
    serveOrder();
    const sent = acceptCheckOut();
    const { user } = renderApp(`${path}/check-out`);
    await screen.findByText('Check out order AKL01-000123');

    await typeTags(user, 'EXC-0001', 'exc-0003');

    expect(
      unit('EXC-0002').getByText('EXC-0003 goes out in place of EXC-0002.'),
    ).toBeInTheDocument();
    expect(unit('EXC-0001').queryByText(/goes out in place of/)).not.toBeInTheDocument();
    await user.click(dialog().getByRole('button', { name: 'Check out' }));

    await screen.findByText('Order AKL01-000123 checked out.');
    expect(sent.body).toEqual({
      units: [
        { assetId: 70, assetTag: 'EXC-0001' },
        { assetId: 71, assetTag: 'EXC-0003' },
      ],
    });
  });

  it('fills in the allocated tags on request, and warns about a unit that cannot go out', async () => {
    serveOrder({
      ...reservedOrder,
      lines: reservedOrder.lines.map((line) => ({
        ...line,
        assets: line.assets.map((asset, i) =>
          i === 0 ? { ...asset, assetStatus: 'UnderRepair' as const } : asset,
        ),
      })),
    });
    const { user } = renderApp(`${path}/check-out`);
    await screen.findByText('Check out order AKL01-000123');

    expect(
      unit('EXC-0001').getByText('EXC-0001 is under repair: scan another unit of this product.'),
    ).toBeInTheDocument();
    await user.click(dialog().getByRole('button', { name: 'Use the allocated tags' }));

    expect(unit('EXC-0001').getByLabelText('Tag')).toHaveValue('EXC-0001');
    expect(unit('EXC-0002').getByLabelText('Tag')).toHaveValue('EXC-0002');
  });

  it('checks the tags before sending them', async () => {
    serveOrder();
    const sent = acceptCheckOut();
    const { user } = renderApp(`${path}/check-out`);
    await screen.findByText('Check out order AKL01-000123');

    await user.click(dialog().getByRole('button', { name: 'Check out' }));
    expect(await unit('EXC-0001').findByText('Scan or type the tag.')).toBeInTheDocument();

    await user.type(unit('EXC-0001').getByLabelText('Tag'), 'EXC1');
    expect(
      await unit('EXC-0001').findByText(
        'Use three capital letters, a hyphen and four digits, such as EXC-0042.',
      ),
    ).toBeInTheDocument();

    await user.clear(unit('EXC-0001').getByLabelText('Tag'));
    await typeTags(user, 'EXC-0001', 'exc-0001');
    await user.click(dialog().getByRole('button', { name: 'Check out' }));
    expect(await unit('EXC-0002').findByText('This tag is already listed.')).toBeInTheDocument();
    expect(sent.keys).toHaveLength(0);
  });

  it('shows the API’s field errors on their units and the rest in the dialog, with a new key next time', async () => {
    serveOrder();
    let refuse = true;
    const sent = acceptCheckOut(() =>
      refuse
        ? problem(400, 'VALIDATION_FAILED', 'One or more values are not valid.', {
            'units[1].assetTag': ['EXC-0009 is not a unit of EXC-17.'],
            'units[0].assetId': ['This unit is not on the order.'],
          })
        : HttpResponse.json(onRentOrder),
    );
    const { user } = renderApp(`${path}/check-out`);
    await screen.findByText('Check out order AKL01-000123');

    await typeTags(user, 'EXC-0001', 'EXC-0009');
    await user.click(dialog().getByRole('button', { name: 'Check out' }));

    expect(
      await unit('EXC-0002').findByText('EXC-0009 is not a unit of EXC-17.'),
    ).toBeInTheDocument();
    expect(dialog().getByText('Some units were not accepted.')).toBeInTheDocument();
    expect(dialog().getByText('This unit is not on the order.')).toBeInTheDocument();

    refuse = false;
    await user.clear(unit('EXC-0002').getByLabelText('Tag'));
    await user.type(unit('EXC-0002').getByLabelText('Tag'), 'EXC-0002');
    await user.click(dialog().getByRole('button', { name: 'Check out' }));

    expect(await screen.findByText('Order AKL01-000123 checked out.')).toBeInTheDocument();
    expect(sent.keys).toHaveLength(2);
    expect(sent.keys[1]).not.toBe(sent.keys[0]);
  });

  it('sends the same key again when the connection failed', async () => {
    serveOrder();
    let fail = true;
    const sent = acceptCheckOut(() =>
      fail ? HttpResponse.error() : HttpResponse.json(onRentOrder),
    );
    const { user } = renderApp(`${path}/check-out`);
    await screen.findByText('Check out order AKL01-000123');

    await typeTags(user, 'EXC-0001', 'EXC-0002');
    await user.click(dialog().getByRole('button', { name: 'Check out' }));
    expect(await dialog().findByText('The server cannot be reached.')).toBeInTheDocument();

    fail = false;
    await user.click(dialog().getByRole('button', { name: 'Check out' }));

    expect(await screen.findByText('Order AKL01-000123 checked out.')).toBeInTheDocument();
    expect(sent.keys).toHaveLength(2);
    expect(sent.keys[1]).toBe(sent.keys[0]);
  });

  it('shows a refusal in the dialog', async () => {
    serveOrder();
    acceptCheckOut(() =>
      problem(409, 'INVALID_TRANSITION', 'The order cannot be checked out before its pickup date.'),
    );
    const { user } = renderApp(`${path}/check-out`);
    await screen.findByText('Check out order AKL01-000123');

    await typeTags(user, 'EXC-0001', 'EXC-0002');
    await user.click(dialog().getByRole('button', { name: 'Check out' }));

    expect(
      await dialog().findByText('The order cannot be checked out before its pickup date.'),
    ).toBeInTheDocument();
  });

  it('closes and loads the order again when someone else changed it', async () => {
    const current = serveOrder();
    acceptCheckOut(() => {
      current.order = {
        ...reservedOrder,
        notes: 'Changed by someone else.',
        version: 'AAAAAAAAG9L=',
      };
      return problem(412, 'STALE_VERSION', 'The order has changed since it was loaded.');
    });
    const { router, user } = renderApp(`${path}/check-out`);
    await screen.findByText('Check out order AKL01-000123');

    await typeTags(user, 'EXC-0001', 'EXC-0002');
    await user.click(dialog().getByRole('button', { name: 'Check out' }));

    expect(await screen.findByText('Someone else changed this order.')).toBeInTheDocument();
    expect(await screen.findByText('Changed by someone else.')).toBeInTheDocument();
    await waitFor(() => expect(router.state.location.pathname).toBe(path));
  });

  it('opens no dialog when the order cannot be checked out', async () => {
    serveOrder(onRentOrder);

    renderApp(`${path}/check-out`);

    await screen.findByRole('heading', { name: 'Order AKL01-000123' });
    await act(() => Promise.resolve());
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });
});
