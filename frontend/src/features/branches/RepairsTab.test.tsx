import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { RepairResponse, RepairStatus } from '../../api/model';
import { admin, auckland, aucklandStaff, north, northManager } from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { problem, server, signedInAs } from '../../test/server';

const open: RepairResponse = {
  id: 7,
  assetId: 1,
  assetTag: 'EXC-0001',
  productId: 5,
  productName: 'Mini excavator',
  branchId: auckland.id,
  orderId: 41,
  description: 'Returned damaged on ORD-41: Bent bucket teeth',
  openedAt: '2027-03-04T17:00:00+13:00',
  openedByName: 'Sam Staff',
  status: 'Open',
  outcome: null,
  cost: null,
  currency: 'NZD',
  closedAt: null,
  closedByName: null,
  closingNote: null,
  daysOpen: 4,
  lines: [],
  repairer: null,
  repairerReference: null,
  scheduledStartAt: null,
  scheduledDays: null,
  version: 'AAAAAAAAB9E=',
};
const closed: RepairResponse = {
  ...open,
  id: 6,
  assetId: 2,
  assetTag: 'EXC-0002',
  orderId: null,
  description: 'Hydraulic leak',
  status: 'Closed',
  outcome: 'Repaired',
  cost: 125.5,
  closedAt: '2027-03-03T10:00:00+13:00',
  closedByName: 'Sam Staff',
  closingNote: 'New seal',
  daysOpen: 2,
};

function serve(
  items: Partial<Record<RepairStatus, RepairResponse[]>> = { Open: [open], Closed: [closed] },
) {
  const asked: string[] = [];
  server.use(
    http.get(`/api/branches/${auckland.id}`, () => HttpResponse.json(auckland)),
    http.get('/api/regions', () => HttpResponse.json([north])),
    http.get(`/api/branches/${auckland.id}/repairs`, ({ request }) => {
      const status = new URL(request.url).searchParams.get('status') as RepairStatus;
      asked.push(status);
      const list = items[status] ?? [];
      return HttpResponse.json({ items: list, page: 1, pageSize: 20, total: list.length });
    }),
  );
  return asked;
}

const path = `/branches/${auckland.id}?tab=repairs`;

describe('repairs', () => {
  it('lists the open repairs with their age and the order, and the closed ones with their cost', async () => {
    const asked = serve();
    server.use(signedInAs(aucklandStaff));
    const { user } = renderApp(path);

    expect(await screen.findByText('EXC-0001')).toBeInTheDocument();
    expect(screen.getByText('Returned damaged on ORD-41: Bent bucket teeth')).toBeInTheDocument();
    expect(screen.getByText('4 days')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Order' })).toHaveAttribute('href', '/orders/41');

    await user.click(screen.getByText('Closed'));

    expect(await screen.findByText('EXC-0002')).toBeInTheDocument();
    expect(screen.getByText('NZD 125.50')).toBeInTheDocument();
    expect(screen.getByText('New seal')).toBeInTheDocument();
    expect(asked).toEqual(['Open', 'Closed']);
  });

  it('says when nothing is under repair', async () => {
    serve({ Open: [], Closed: [] });
    server.use(signedInAs(aucklandStaff));
    renderApp(path);

    expect(await screen.findByText('No units are under repair.')).toBeInTheDocument();
  });

  it('lets staff of the branch close a repair as repaired with its cost and a note, and sends the version it loaded', async () => {
    serve();
    let sent: unknown;
    let ifMatch: string | null = null;
    server.use(
      signedInAs(aucklandStaff),
      http.post('/api/repairs/7/close', async ({ request }) => {
        sent = await request.json();
        ifMatch = request.headers.get('If-Match');
        return HttpResponse.json({ ...open, status: 'Closed', outcome: 'Repaired' });
      }),
    );
    const { user } = renderApp(path);

    await user.click(await screen.findByRole('button', { name: 'Close repair' }));
    const dialog = await screen.findByRole('dialog', { name: 'Close the repair of EXC-0001' });
    expect(within(dialog).getByRole('radio', { name: /Not worth repairing/ })).toBeDisabled();
    await user.type(within(dialog).getByLabelText(/Cost/), '125.5');
    await user.type(within(dialog).getByLabelText('Note'), 'New seal');
    await user.click(within(dialog).getByRole('button', { name: 'Close repair' }));

    expect(await screen.findByText('EXC-0001 is back in service.')).toBeInTheDocument();
    expect(sent).toEqual({ outcome: 'Repaired', cost: 125.5, note: 'New seal' });
    expect(ifMatch).toBe(`"${open.version}"`);
  });

  it('closes with parts and labour instead of one cost', async () => {
    serve();
    let sent: unknown;
    server.use(
      signedInAs(aucklandStaff),
      http.post('/api/repairs/7/close', async ({ request }) => {
        sent = await request.json();
        return HttpResponse.json({ ...open, status: 'Closed', outcome: 'Repaired' });
      }),
    );
    const { user } = renderApp(path);

    await user.click(await screen.findByRole('button', { name: 'Close repair' }));
    const dialog = await screen.findByRole('dialog', { name: 'Close the repair of EXC-0001' });
    await user.click(within(dialog).getByRole('button', { name: 'Add part or labour' }));
    await user.type(within(dialog).getByLabelText('Item'), 'Seal kit');
    await user.type(within(dialog).getByLabelText(/Unit cost/), '45.5');
    expect(within(dialog).queryByLabelText(/^Cost/)).toBeNull();
    await user.click(within(dialog).getByRole('button', { name: 'Close repair' }));

    expect(await screen.findByText('EXC-0001 is back in service.')).toBeInTheDocument();
    expect(sent).toEqual({
      outcome: 'Repaired',
      cost: null,
      note: null,
      lines: [{ kind: 'Part', description: 'Seal kit', quantity: 1, unitCost: 45.5 }],
    });
  });

  it('starts a booked repair', async () => {
    serve({
      Scheduled: [
        {
          ...open,
          status: 'Scheduled',
          scheduledStartAt: '2027-03-09T08:00:00+13:00',
          scheduledDays: 2,
        },
      ],
    });
    let ifMatch: string | null = null;
    server.use(
      signedInAs(aucklandStaff),
      http.post('/api/repairs/7/start', ({ request }) => {
        ifMatch = request.headers.get('If-Match');
        return HttpResponse.json(open);
      }),
    );
    const { user } = renderApp(path);

    await user.click(await screen.findByText('Booked'));
    await user.click(await screen.findByRole('button', { name: 'Start' }));

    expect(await screen.findByText('EXC-0001 is under repair.')).toBeInTheDocument();
    expect(ifMatch).toBe(`"${open.version}"`);
  });

  it('names an outside repairer', async () => {
    serve();
    let sent: unknown;
    server.use(
      signedInAs(aucklandStaff),
      http.put('/api/repairs/7', async ({ request }) => {
        sent = await request.json();
        return HttpResponse.json({ ...open, repairer: 'Coast Hydraulics' });
      }),
    );
    const { user } = renderApp(path);

    await user.click(await screen.findByRole('button', { name: 'Repairer' }));
    const dialog = await screen.findByRole('dialog', { name: 'Outside repairer of EXC-0001' });
    await user.type(within(dialog).getByLabelText('Repairer'), 'Coast Hydraulics');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));

    await waitFor(() =>
      expect(sent).toEqual({
        description: open.description,
        repairer: 'Coast Hydraulics',
        repairerReference: null,
      }),
    );
  });

  it('lets a region manager retire the unit, with a warning that it is final', async () => {
    serve();
    let sent: unknown;
    server.use(
      signedInAs(northManager),
      http.post('/api/repairs/7/close', async ({ request }) => {
        sent = await request.json();
        return HttpResponse.json({ ...open, status: 'Closed', outcome: 'Retired' });
      }),
    );
    const { user } = renderApp(path);

    await user.click(await screen.findByRole('button', { name: 'Close repair' }));
    const dialog = await screen.findByRole('dialog', { name: 'Close the repair of EXC-0001' });
    await user.click(within(dialog).getByRole('radio', { name: /Not worth repairing/ }));
    expect(within(dialog).getByText(/Retired is final/)).toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: 'Close repair' }));

    expect(await screen.findByText('EXC-0001 is retired.')).toBeInTheDocument();
    expect(sent).toEqual({ outcome: 'Retired', cost: null, note: null });
  });

  it('reloads the list when someone else closed the repair first', async () => {
    serve();
    server.use(
      signedInAs(admin),
      http.post('/api/repairs/7/close', () =>
        problem(412, 'STALE_VERSION', 'The record has changed since you loaded it.'),
      ),
    );
    const { user } = renderApp(path);

    await user.click(await screen.findByRole('button', { name: 'Close repair' }));
    const dialog = await screen.findByRole('dialog', { name: 'Close the repair of EXC-0001' });
    await user.click(within(dialog).getByRole('button', { name: 'Close repair' }));

    expect(await screen.findByText('Someone else changed this repair.')).toBeInTheDocument();
  });

  it('gives a staff member of another branch no way to close a repair', async () => {
    serve();
    server.use(signedInAs({ ...aucklandStaff, homeBranchId: 99 }));
    renderApp(path);

    expect(await screen.findByText('EXC-0001')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Close repair' })).toBeNull();
  });
});
