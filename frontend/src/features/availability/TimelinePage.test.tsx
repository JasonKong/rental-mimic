import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { MeResponse, TimelineResponse } from '../../api/model';
import {
  auckland,
  aucklandStaff,
  australiaManager,
  miniExcavator,
  northManager,
} from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { server, signedInAs } from '../../test/server';
import { lastQuery, queryOf, record, serveLookups } from './availabilityTestData';

const hold =
  'Hold: Tue 2 Mar, 8:00 am to Tue 2 Mar, 5:00 pm; turnaround until Tue 2 Mar, 6:30 pm; expires Mon 1 Mar, 10:15 pm';
const service = 'Maintenance (Annual service): Wed 3 Mar, 12:00 am to Thu 4 Mar, 12:00 am';
const order =
  'Order: Fri 26 Feb, 8:00 am to Mon 1 Mar, 10:00 am; turnaround until Mon 1 Mar, 11:30 am';

/** The week from Monday 1 March 2027 at Auckland. */
function weekOf(from: string, to: string): TimelineResponse {
  return {
    branchId: auckland.id,
    productId: miniExcavator.id,
    from: `${from}:00+13:00`,
    to: `${to}:00+13:00`,
    turnaroundMinutes: 90,
    assets: [
      {
        assetId: 70,
        assetTag: 'EXC-0001',
        status: 'InService',
        bookings: [
          {
            id: 1,
            groupId: 'hold-group',
            kind: 'Hold',
            startAt: '2027-03-02T08:00:00+13:00',
            endAt: '2027-03-02T17:00:00+13:00',
            blockedUntil: '2027-03-02T18:30:00+13:00',
            expiresAt: '2027-03-01T22:15:00+13:00',
            note: null,
          },
        ],
      },
      {
        assetId: 71,
        assetTag: 'EXC-0002',
        status: 'UnderRepair',
        bookings: [
          {
            id: 2,
            groupId: 'maintenance-group',
            kind: 'Maintenance',
            startAt: '2027-03-03T00:00:00+13:00',
            endAt: '2027-03-04T00:00:00+13:00',
            blockedUntil: '2027-03-04T00:00:00+13:00',
            expiresAt: null,
            note: 'Annual service',
          },
        ],
      },
      {
        assetId: 72,
        assetTag: 'EXC-0003',
        status: 'InService',
        bookings: [
          {
            id: 3,
            groupId: 'order-group',
            kind: 'Order',
            startAt: '2027-02-26T08:00:00+13:00',
            endAt: '2027-03-01T10:00:00+13:00',
            blockedUntil: '2027-03-01T11:30:00+13:00',
            expiresAt: null,
            note: null,
          },
        ],
      },
    ],
  };
}

function serveTimeline(me: MeResponse) {
  server.use(signedInAs(me));
  serveLookups();
  return record('/api/availability/timeline', (params) =>
    weekOf(params.get('from') ?? '', params.get('to') ?? ''),
  );
}

const url = `/availability/timeline?branchId=${auckland.id}&productId=${miniExcavator.id}&start=2027-03-01`;

describe('availability timeline', () => {
  it('draws a bar per booking where it falls in the week, with its turnaround', async () => {
    const requests = serveTimeline(aucklandStaff);
    renderApp(url);

    const maintenance = await screen.findByRole('img', { name: service });
    expect(lastQuery(requests)).toEqual({
      branchId: String(auckland.id),
      productId: String(miniExcavator.id),
      from: '2027-03-01T00:00',
      to: '2027-03-08T00:00',
    });
    // Wednesday is the third of seven days.
    expect(parseFloat(maintenance.style.left)).toBeCloseTo((2 / 7) * 100, 3);
    expect(parseFloat(maintenance.style.width)).toBeCloseTo((1 / 7) * 100, 3);
    // The order began before the week: its bar starts at the left edge.
    expect(screen.getByRole('img', { name: order }).style.left).toBe('0%');
    expect(screen.getByRole('img', { name: hold })).toHaveAttribute('title', hold);
    expect(screen.getByRole('columnheader', { name: 'Wed 3' })).toBeInTheDocument();
    expect(
      within(screen.getByRole('row', { name: 'EXC-0002' })).getByText('Under repair'),
    ).toBeVisible();
    expect(
      screen.getByText(
        "Times are on the branch's clock (Pacific/Auckland). Turnaround after each hire: 1 h 30 min.",
      ),
    ).toBeInTheDocument();
  });

  it('moves by the span and shows two weeks, all through the URL', async () => {
    const requests = serveTimeline(aucklandStaff);
    const { router, user } = renderApp(url);
    await screen.findByRole('img', { name: hold });

    await user.click(screen.getByText('2 weeks'));
    await waitFor(() =>
      expect(queryOf(router.state.location.search)).toMatchObject({ days: '14' }),
    );
    await waitFor(() => expect(lastQuery(requests)).toMatchObject({ to: '2027-03-15T00:00' }));

    await user.click(screen.getByRole('button', { name: 'Later' }));
    await waitFor(() =>
      expect(queryOf(router.state.location.search)).toMatchObject({
        start: '2027-03-15',
        days: '14',
      }),
    );
    await waitFor(() =>
      expect(lastQuery(requests)).toMatchObject({
        from: '2027-03-15T00:00',
        to: '2027-03-29T00:00',
      }),
    );
    expect(screen.getByLabelText('First day')).toHaveValue('2027-03-15');
  });

  it.each([
    ['staff', aucklandStaff],
    ['the manager of another region', australiaManager],
  ])('lets %s look but not block or remove', async (_, me) => {
    serveTimeline(me);
    renderApp(url);

    expect(await screen.findByRole('img', { name: service })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: service })).toBeNull();
    expect(screen.queryByRole('button', { name: /Block for maintenance/ })).toBeNull();
  });

  it("blocks assets for maintenance for the branch's manager, with an idempotency key", async () => {
    const requests = serveTimeline(northManager);
    let sent: unknown;
    let key: string | null = null;
    server.use(
      http.post('/api/availability/maintenance', async ({ request }) => {
        key = request.headers.get('Idempotency-Key');
        sent = await request.json();
        return HttpResponse.json(
          {
            groupId: 'new-group',
            branchId: auckland.id,
            startAt: '2027-03-01T08:00:00+13:00',
            endAt: '2027-03-01T17:00:00+13:00',
            note: 'Brake check',
            assets: [{ assetId: 70, assetTag: 'EXC-0001' }],
          },
          { status: 201 },
        );
      }),
    );
    const { user } = renderApp(url);

    await user.click(await screen.findByRole('button', { name: /Block for maintenance/ }));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByLabelText('Starts')).toHaveValue('2027-03-01T08:00');
    expect(within(dialog).getByLabelText('Ends')).toHaveValue('2027-03-01T17:00');
    await user.click(within(dialog).getByRole('combobox', { name: 'Assets' }));
    await user.click(await screen.findByTitle('EXC-0001'));
    await user.type(within(dialog).getByLabelText('Note'), ' Brake check ');
    const asked = requests.length;
    await user.click(within(dialog).getByRole('button', { name: 'Block' }));

    expect(await screen.findByText('EXC-0001 blocked for maintenance.')).toBeInTheDocument();
    expect(sent).toEqual({
      assetIds: [70],
      startAt: '2027-03-01T08:00',
      endAt: '2027-03-01T17:00',
      note: 'Brake check',
    });
    expect(key).toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/);
    await waitFor(() => expect(requests.length).toBeGreaterThan(asked));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
  });

  it('checks the dialog before sending and shows a clash on the assets', async () => {
    serveTimeline(northManager);
    const keys: (string | null)[] = [];
    server.use(
      http.post('/api/availability/maintenance', ({ request }) => {
        keys.push(request.headers.get('Idempotency-Key'));
        return HttpResponse.json(
          {
            status: 409,
            code: 'CONFLICT',
            title: 'Some of the assets are booked in this period.',
            detail: 'Booked: EXC-0001.',
          },
          { status: 409, headers: { 'Content-Type': 'application/problem+json' } },
        );
      }),
    );
    const { user } = renderApp(url);

    await user.click(await screen.findByRole('button', { name: /Block for maintenance/ }));
    const dialog = await screen.findByRole('dialog');
    await user.clear(within(dialog).getByLabelText('Ends'));
    await user.click(within(dialog).getByRole('button', { name: 'Block' }));
    // Each field shows its error when its own validation settles, not all at once.
    expect(await within(dialog).findByText('Choose 1 to 20 different assets.')).toBeInTheDocument();
    expect(await within(dialog).findByText('Choose when it ends.')).toBeInTheDocument();
    expect(await within(dialog).findByText('Say what the maintenance is.')).toBeInTheDocument();
    expect(keys).toHaveLength(0);

    await user.click(within(dialog).getByRole('combobox', { name: 'Assets' }));
    await user.click(await screen.findByTitle('EXC-0001'));
    await user.type(within(dialog).getByLabelText('Ends'), '2027-03-01T07:00');
    await user.type(within(dialog).getByLabelText('Note'), 'Brake check');
    await user.click(within(dialog).getByRole('button', { name: 'Block' }));
    expect(await within(dialog).findByText('End after the start.')).toBeInTheDocument();

    await user.clear(within(dialog).getByLabelText('Ends'));
    await user.type(within(dialog).getByLabelText('Ends'), '2027-03-01T17:00');
    await user.click(within(dialog).getByRole('button', { name: 'Block' }));
    expect(await within(dialog).findByText('Booked: EXC-0001.')).toBeInTheDocument();

    await user.click(within(dialog).getByRole('button', { name: 'Block' }));
    await waitFor(() => expect(keys).toHaveLength(2));
    // The API answered the first request, so the second is a new one with a new key.
    expect(keys[1]).not.toBe(keys[0]);
  });

  it('removes a maintenance block after asking', async () => {
    const requests = serveTimeline(northManager);
    let removed: string | undefined;
    server.use(
      http.delete('/api/availability/maintenance/:groupId', ({ params }) => {
        removed = String(params.groupId);
        return new HttpResponse(null, { status: 204 });
      }),
    );
    const { user } = renderApp(url);

    await user.click(await screen.findByRole('button', { name: service }));
    expect(await screen.findByText('Remove this maintenance block?')).toBeInTheDocument();
    const asked = requests.length;
    await user.click(screen.getByRole('button', { name: 'Remove' }));

    expect(await screen.findByText('The maintenance block is removed.')).toBeInTheDocument();
    expect(removed).toBe('maintenance-group');
    await waitFor(() => expect(requests.length).toBeGreaterThan(asked));
  });
});
