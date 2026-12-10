import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { AssetResponse, AssetStatusChangeResponse } from '../../api/model';
import {
  admin,
  auckland,
  aucklandExcavator,
  aucklandStaff,
  australiaManager,
  northManager,
} from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { problem, server, signedInAs } from '../../test/server';

const repaired: AssetStatusChangeResponse[] = [
  {
    id: 2,
    fromStatus: 'UnderRepair',
    toStatus: 'InService',
    reason: 'Seal replaced',
    at: '2027-03-01T21:00:00Z',
    by: 2,
    byName: 'Noa North',
  },
  {
    id: 1,
    fromStatus: 'InService',
    toStatus: 'UnderRepair',
    reason: 'Hydraulic leak',
    at: '2027-02-27T03:30:00Z',
    by: 2,
    byName: 'Noa North',
  },
];

/** GET /api/assets/70 and its history answer with whatever `current` holds at the time. */
function serveExcavator(
  current: { asset: AssetResponse; history: AssetStatusChangeResponse[] } = {
    asset: aucklandExcavator,
    history: repaired,
  },
) {
  server.use(
    http.get(`/api/assets/${aucklandExcavator.id}`, () => HttpResponse.json(current.asset)),
    http.get(`/api/assets/${aucklandExcavator.id}/status-changes`, () =>
      HttpResponse.json(current.history),
    ),
    http.get(`/api/assets/${aucklandExcavator.id}/repairs`, () => HttpResponse.json([])),
  );
  return current;
}

const url = `/assets/${aucklandExcavator.id}`;

describe('asset page', () => {
  it('shows staff the asset and its history in the branch time zone, without changes to make', async () => {
    serveExcavator();
    server.use(signedInAs(aucklandStaff));
    renderApp(url);

    expect(await screen.findByRole('heading', { name: 'EXC-0001' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'EXC-17 Mini excavator' })).toHaveAttribute(
      'href',
      `/catalogue/products/${aucklandExcavator.productId}`,
    );
    expect(screen.getByText('ME17-2026-001')).toBeInTheDocument();
    expect(await screen.findByText('2 Mar 2027, 10:00 am (Pacific/Auckland)')).toBeInTheDocument();
    expect(screen.getByText('Under repair → In service')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Change status/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Save' })).not.toBeInTheDocument();
  });

  it.each([
    ['the region manager', northManager, true],
    ['another region manager', australiaManager, false],
    ['an admin', admin, true],
  ])('lets %s change the status: %s', async (_, me, allowed) => {
    serveExcavator();
    server.use(signedInAs(me));
    renderApp(url);

    await screen.findByRole('heading', { name: 'EXC-0001' });
    if (allowed) {
      expect(screen.getByRole('button', { name: /Change status/ })).toBeInTheDocument();
    } else {
      expect(screen.queryByRole('button', { name: /Change status/ })).not.toBeInTheDocument();
    }
  });

  it('changes the status with a reason and the version that was loaded', async () => {
    const current = serveExcavator({ asset: aucklandExcavator, history: [] });
    let ifMatch: string | null = null;
    let sent: unknown;
    server.use(
      signedInAs(northManager),
      http.post(`/api/assets/${aucklandExcavator.id}/status`, async ({ request }) => {
        ifMatch = request.headers.get('If-Match');
        sent = await request.json();
        current.asset = { ...aucklandExcavator, status: 'Retired', version: 'AAAAAAAAD9I=' };
        current.history = [{ ...repaired[1]!, toStatus: 'Retired', at: '2027-03-01T09:00:00Z' }];
        return HttpResponse.json(current.asset);
      }),
    );
    const { user } = renderApp(url);

    await user.click(await screen.findByRole('button', { name: /Change status/ }));
    const dialog = await screen.findByRole('dialog', { name: 'Change the status of EXC-0001' });
    expect(within(dialog).queryByRole('radio', { name: 'In service' })).not.toBeInTheDocument();
    await user.click(within(dialog).getByRole('radio', { name: 'Retired' }));
    await user.type(within(dialog).getByLabelText('Reason'), 'Written off');
    await user.click(within(dialog).getByRole('button', { name: 'Change status' }));

    expect(await screen.findByText('EXC-0001 is now retired.')).toBeInTheDocument();
    expect(ifMatch).toBe(`"${aucklandExcavator.version}"`);
    expect(sent).toEqual({ status: 'Retired', reason: 'Written off' });
    expect(await screen.findByText('In service → Retired')).toBeInTheDocument();
    expect(screen.getByText('Retired', { selector: '.ant-tag' })).toBeInTheDocument();
  });

  it('lets staff of the branch send a unit in service for repair', async () => {
    serveExcavator();
    let sent: unknown;
    server.use(
      signedInAs(aucklandStaff),
      http.post(`/api/assets/${aucklandExcavator.id}/repairs`, async ({ request }) => {
        sent = await request.json();
        return HttpResponse.json({}, { status: 201 });
      }),
    );
    const { user } = renderApp(url);

    await user.click(await screen.findByRole('button', { name: /Send for repair/ }));
    const dialog = await screen.findByRole('dialog', { name: 'Send EXC-0001 for repair' });
    await user.click(within(dialog).getByRole('button', { name: 'Send for repair' }));
    expect(await within(dialog).findByText('Describe what is wrong.')).toBeInTheDocument();
    await user.type(within(dialog).getByLabelText('What is wrong'), 'Hydraulic leak');
    await user.click(within(dialog).getByRole('button', { name: 'Send for repair' }));

    expect(await screen.findByText('EXC-0001 is under repair.')).toBeInTheDocument();
    expect(sent).toEqual({ description: 'Hydraulic leak' });
  });

  it("shows the unit's repairs to those who work at its branch, and offers no repair to others", async () => {
    serveExcavator({ asset: { ...aucklandExcavator, status: 'UnderRepair' }, history: repaired });
    server.use(
      signedInAs(aucklandStaff),
      http.get(`/api/assets/${aucklandExcavator.id}/repairs`, () =>
        HttpResponse.json([
          {
            id: 7,
            assetId: aucklandExcavator.id,
            assetTag: 'EXC-0001',
            productId: aucklandExcavator.productId,
            productName: aucklandExcavator.productName,
            branchId: auckland.id,
            orderId: null,
            description: 'Hydraulic leak',
            openedAt: '2027-03-04T15:45:00+13:00',
            openedByName: 'Sam Staff',
            status: 'Open',
            outcome: null,
            cost: null,
            currency: 'NZD',
            closedAt: null,
            closedByName: null,
            closingNote: null,
            daysOpen: 3,
            version: 'AAAAAAAAB9E=',
          },
        ]),
      ),
    );
    renderApp(url);

    expect(await screen.findByText('Hydraulic leak')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Open for 3 days' })).toHaveAttribute(
      'href',
      `/branches/${auckland.id}?tab=repairs`,
    );
    expect(screen.queryByRole('button', { name: /Send for repair/ })).toBeNull();
  });

  it('shows staff of another branch neither the repairs nor a way to send the unit for repair', async () => {
    serveExcavator();
    server.use(signedInAs({ ...aucklandStaff, homeBranchId: 99 }));
    renderApp(url);

    await screen.findByRole('heading', { name: 'EXC-0001' });
    expect(screen.queryByText('Repairs')).toBeNull();
    expect(screen.queryByRole('button', { name: /Send for repair/ })).toBeNull();
  });

  it('warns that retired is final and asks for a reason', async () => {
    serveExcavator();
    server.use(signedInAs(admin));
    const { user } = renderApp(url);

    await user.click(await screen.findByRole('button', { name: /Change status/ }));
    const dialog = await screen.findByRole('dialog');
    await user.click(within(dialog).getByRole('radio', { name: 'Retired' }));
    await user.click(within(dialog).getByRole('button', { name: 'Change status' }));

    expect(within(dialog).getByText(/Retired is final/)).toBeInTheDocument();
    expect(await within(dialog).findByText('Enter a reason.')).toBeInTheDocument();
  });

  it('reloads the asset when someone else changed it first', async () => {
    const current = serveExcavator();
    server.use(
      signedInAs(northManager),
      http.post(`/api/assets/${aucklandExcavator.id}/status`, () => {
        current.asset = { ...aucklandExcavator, status: 'Retired', version: 'AAAAAAAAD9M=' };
        return problem(412, 'STALE_VERSION', 'The record has changed since you loaded it.');
      }),
    );
    const { user } = renderApp(url);

    await user.click(await screen.findByRole('button', { name: /Change status/ }));
    const dialog = await screen.findByRole('dialog');
    await user.click(within(dialog).getByRole('radio', { name: 'Retired' }));
    await user.type(within(dialog).getByLabelText('Reason'), 'Leak');
    await user.click(within(dialog).getByRole('button', { name: 'Change status' }));

    expect(await screen.findByText('Someone else changed this asset.')).toBeInTheDocument();
    expect(await screen.findByText('Retired', { selector: '.ant-tag' })).toBeInTheDocument();
    await waitFor(() =>
      expect(screen.queryByRole('button', { name: /Change status/ })).not.toBeInTheDocument(),
    );
  });

  it('shows the API refusing to bring a retired asset back', async () => {
    serveExcavator();
    server.use(
      signedInAs(admin),
      http.post(`/api/assets/${aucklandExcavator.id}/status`, () =>
        problem(409, 'INVALID_TRANSITION', 'A retired asset stays retired.'),
      ),
    );
    const { user } = renderApp(url);

    await user.click(await screen.findByRole('button', { name: /Change status/ }));
    const dialog = await screen.findByRole('dialog');
    await user.click(within(dialog).getByRole('radio', { name: 'Retired' }));
    await user.type(within(dialog).getByLabelText('Reason'), 'Leak');
    await user.click(within(dialog).getByRole('button', { name: 'Change status' }));

    expect(await screen.findByText('A retired asset stays retired.')).toBeInTheDocument();
  });

  it('lets an admin correct the serial number with the version that was loaded', async () => {
    serveExcavator();
    let ifMatch: string | null = null;
    let sent: unknown;
    server.use(
      signedInAs(admin),
      http.put(`/api/assets/${aucklandExcavator.id}`, async ({ request }) => {
        ifMatch = request.headers.get('If-Match');
        sent = await request.json();
        return HttpResponse.json({
          ...aucklandExcavator,
          serialNumber: 'ME17-2026-009',
          version: 'AAAAAAAAD9U=',
        });
      }),
    );
    const { user } = renderApp(url);
    const serial = await screen.findByLabelText('Serial number');

    await user.clear(serial);
    await user.type(serial, 'ME17-2026-009');
    await user.click(screen.getByRole('button', { name: 'Save' }));

    expect(await screen.findByText('Asset EXC-0001 saved.')).toBeInTheDocument();
    expect(ifMatch).toBe(`"${aucklandExcavator.version}"`);
    expect(sent).toEqual({ serialNumber: 'ME17-2026-009', acquiredOn: '2026-06-01' });
  });

  it('shows the API refusing a future acquisition date on the field', async () => {
    serveExcavator();
    server.use(
      signedInAs(admin),
      http.put(`/api/assets/${aucklandExcavator.id}`, () =>
        problem(400, 'VALIDATION_FAILED', 'One or more fields are invalid.', {
          acquiredOn: ["The date cannot be after today at the asset's branch."],
        }),
      ),
    );
    const { user } = renderApp(url);

    await user.click(await screen.findByRole('button', { name: 'Save' }));

    expect(
      await screen.findByText("The date cannot be after today at the asset's branch."),
    ).toBeInTheDocument();
  });

  it('shows Not found for an asset that does not exist', async () => {
    server.use(
      signedInAs(aucklandStaff),
      http.get('/api/assets/99', () => problem(404, 'NOT_FOUND', 'The asset was not found.')),
    );
    renderApp('/assets/99');

    expect(await screen.findByText('Not found')).toBeInTheDocument();
  });
});
