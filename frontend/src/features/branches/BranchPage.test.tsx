import { screen, waitFor } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { BranchResponse } from '../../api/model';
import { admin, auckland, aucklandStaff, north, northManager } from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { problem, server, signedInAs } from '../../test/server';

/** GET /api/branches/10 answers with whatever `current` holds at the time. */
function serveAuckland(current: { branch: BranchResponse } = { branch: auckland }) {
  server.use(
    http.get(`/api/branches/${auckland.id}`, () => HttpResponse.json(current.branch)),
    http.get('/api/regions', () => HttpResponse.json([north])),
  );
  return current;
}

describe('branch reminders', () => {
  it('lets an admin turn them off with the version that was loaded', async () => {
    serveAuckland();
    let sent: unknown;
    let ifMatch: string | null = null;
    server.use(
      signedInAs(admin),
      http.put(`/api/branches/${auckland.id}/reminders`, async ({ request }) => {
        ifMatch = request.headers.get('If-Match');
        sent = await request.json();
        return HttpResponse.json({ ...auckland, remindersEnabled: false, version: 'AAAAAAAAB9I=' });
      }),
    );
    const { user } = renderApp(`/branches/${auckland.id}`);

    await user.click(await screen.findByRole('switch', { name: 'Send reminders to customers' }));

    expect(await screen.findByText('Reminders are off.')).toBeInTheDocument();
    expect(sent).toEqual({ enabled: false });
    expect(ifMatch).toBe(`"${auckland.version}"`);
  });

  it('shows staff whether they are on, without a switch', async () => {
    serveAuckland();
    server.use(signedInAs(aucklandStaff));
    renderApp(`/branches/${auckland.id}`);

    expect(await screen.findByText('Customer reminders')).toBeInTheDocument();
    expect(screen.queryByRole('switch', { name: 'Send reminders to customers' })).toBeNull();
  });
});

describe('branch details', () => {
  it('saves with the version that was loaded', async () => {
    serveAuckland();
    let ifMatch: string | null = null;
    let sent: unknown;
    server.use(
      signedInAs(admin),
      http.put(`/api/branches/${auckland.id}`, async ({ request }) => {
        ifMatch = request.headers.get('If-Match');
        sent = await request.json();
        return HttpResponse.json({
          ...auckland,
          name: 'Auckland Central',
          version: 'AAAAAAAAB9I=',
        });
      }),
    );
    const { user } = renderApp(`/branches/${auckland.id}`);
    const name = await screen.findByLabelText('Name');

    await user.clear(name);
    await user.type(name, 'Auckland Central');
    await user.click(screen.getByRole('switch', { name: 'Active' }));
    await user.click(screen.getByRole('button', { name: 'Save details' }));

    expect(await screen.findByText('Branch AKL01 saved.')).toBeInTheDocument();
    expect(ifMatch).toBe(`"${auckland.version}"`);
    expect(sent).toEqual({
      name: 'Auckland Central',
      regionId: auckland.regionId,
      timeZoneId: auckland.timeZoneId,
      addressLine: auckland.addressLine,
      city: auckland.city,
      postcode: auckland.postcode,
      phone: auckland.phone,
      isActive: false,
      slug: auckland.slug,
    });
    expect(screen.getByRole('heading', { name: 'AKL01 Auckland Central' })).toBeInTheDocument();
  });

  it('reloads the branch when someone else saved it first', async () => {
    const current = serveAuckland();
    server.use(
      signedInAs(admin),
      http.put(`/api/branches/${auckland.id}`, () => {
        current.branch = { ...auckland, phone: '09 111 1111', version: 'AAAAAAAAB9M=' };
        return problem(412, 'STALE_VERSION', 'The record has changed since you loaded it.');
      }),
    );
    const { user } = renderApp(`/branches/${auckland.id}`);
    const name = await screen.findByLabelText('Name');

    await user.type(name, ' North');
    await user.click(screen.getByRole('button', { name: 'Save details' }));

    expect(await screen.findByText('Someone else changed this branch.')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByLabelText('Phone')).toHaveValue('09 111 1111'));
    expect(screen.getByLabelText('Name')).toHaveValue('Auckland');
  });

  it.each([
    ['staff', aucklandStaff],
    ['a region manager', northManager],
  ])('shows %s the details without a form', async (_, me) => {
    serveAuckland();
    server.use(signedInAs(me));
    renderApp(`/branches/${auckland.id}`);

    expect(await screen.findByText(auckland.addressLine)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Save details' })).not.toBeInTheDocument();
    expect(screen.queryByLabelText('Name')).not.toBeInTheDocument();
  });

  it('shows Not found for a branch that does not exist', async () => {
    server.use(
      signedInAs(aucklandStaff),
      http.get('/api/branches/99', () => problem(404, 'NOT_FOUND', 'The branch was not found.')),
    );
    renderApp('/branches/99');
    expect(await screen.findByText('Not found')).toBeInTheDocument();
  });

  it('shows Not found for an address that is not a branch id', async () => {
    server.use(signedInAs(aucklandStaff));
    renderApp('/branches/abc');
    expect(await screen.findByText('Not found')).toBeInTheDocument();
  });
});
