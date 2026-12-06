import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { MeResponse, RegionResponse } from '../../api/model';
import { admin, australia, north, northManager } from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { problem, server, signedInAs } from '../../test/server';

async function openRegions(me: MeResponse, regions: RegionResponse[] = [north, australia]) {
  server.use(
    signedInAs(me),
    http.get('/api/regions', () => HttpResponse.json(regions)),
  );
  const app = renderApp('/regions');
  await screen.findByText(australia.name);
  return { ...app, regions };
}

describe('regions', () => {
  it('lists each region with its rate and a link to its branches', async () => {
    await openRegions(northManager);

    const row = screen.getByRole('row', { name: /North/ });
    expect(within(row).getByText('NZD')).toBeInTheDocument();
    expect(within(row).getByText('15%')).toBeInTheDocument();
    expect(within(row).getByRole('link', { name: '2' })).toHaveAttribute(
      'href',
      `/branches?regionId=${north.id}`,
    );
    expect(screen.queryByRole('button', { name: /New region/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Edit/ })).not.toBeInTheDocument();
  });

  it('lets an admin create a region', async () => {
    let sent: unknown;
    const { user, regions } = await openRegions(admin);
    server.use(
      http.post('/api/regions', async ({ request }) => {
        sent = await request.json();
        const created = {
          id: 2,
          code: 'CEN',
          name: 'Central',
          currency: 'NZD',
          taxRate: 0.15,
          branchCount: 0,
        } as const;
        regions.push(created);
        return HttpResponse.json(created, { status: 201 });
      }),
    );

    await user.click(screen.getByRole('button', { name: /New region/ }));
    const dialog = await screen.findByRole('dialog', { name: 'New region' });
    await user.type(within(dialog).getByLabelText('Code'), 'cen');
    await user.type(within(dialog).getByLabelText('Name'), 'Central');
    await user.click(within(dialog).getByLabelText('Currency'));
    await user.click(await screen.findByTitle('NZD'));
    await user.type(within(dialog).getByLabelText('Tax rate'), '0.15');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));

    expect(await screen.findByText('Region CEN saved.')).toBeInTheDocument();
    expect(sent).toEqual({ code: 'CEN', name: 'Central', currency: 'NZD', taxRate: 0.15 });
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(await screen.findByText('Central')).toBeInTheDocument();
  });

  it.each([
    ['15', 'Enter a rate from 0 to 0.9999, such as 0.15 for 15 %.'],
    ['0.12345', 'Use at most four decimal places.'],
  ])('refuses a tax rate of %s', async (rate, message) => {
    const { user } = await openRegions(admin);

    await user.click(screen.getByRole('button', { name: /New region/ }));
    const dialog = await screen.findByRole('dialog', { name: 'New region' });
    await user.type(within(dialog).getByLabelText('Tax rate'), rate);
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));

    expect(await within(dialog).findByText(message)).toBeInTheDocument();
  });

  it("shows the API's error on the code", async () => {
    server.use(
      http.post('/api/regions', () =>
        problem(400, 'VALIDATION_FAILED', 'One or more fields are invalid.', {
          code: ['Region code NTH is already used.'],
        }),
      ),
    );
    const { user } = await openRegions(admin);

    await user.click(screen.getByRole('button', { name: /New region/ }));
    const dialog = await screen.findByRole('dialog', { name: 'New region' });
    await user.type(within(dialog).getByLabelText('Code'), 'NTH');
    await user.type(within(dialog).getByLabelText('Name'), 'Northland');
    await user.click(within(dialog).getByLabelText('Currency'));
    await user.click(await screen.findByTitle('NZD'));
    await user.type(within(dialog).getByLabelText('Tax rate'), '0.15');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));

    expect(await within(dialog).findByText('Region code NTH is already used.')).toBeInTheDocument();
  });

  it('edits a region without sending its code', async () => {
    let sent: unknown;
    server.use(
      http.put(`/api/regions/${north.id}`, async ({ request }) => {
        sent = await request.json();
        return HttpResponse.json({ ...north, name: 'Northern' });
      }),
    );
    const { user } = await openRegions(admin);

    await user.click(screen.getByRole('button', { name: 'Edit North' }));
    const dialog = await screen.findByRole('dialog', { name: 'Edit North' });
    expect(within(dialog).getByLabelText('Code')).toBeDisabled();
    const name = within(dialog).getByLabelText('Name');
    await user.clear(name);
    await user.type(name, 'Northern');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));

    expect(await screen.findByText('Region NTH saved.')).toBeInTheDocument();
    expect(sent).toEqual({ name: 'Northern', currency: 'NZD', taxRate: 0.15 });
  });
});
