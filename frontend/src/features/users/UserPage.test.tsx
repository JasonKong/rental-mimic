import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { UserResponse } from '../../api/model';
import { admin, auckland, australia, north, summaryOf } from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { server, signedInAs } from '../../test/server';
import { adminUser, samStaff } from './userTestData';

/** GET /api/users/{id} answers with whatever `current` holds, plus the branches and regions. */
function serveUser(current: { user: UserResponse }) {
  server.use(
    signedInAs(admin),
    http.get(`/api/users/${current.user.id}`, () => HttpResponse.json(current.user)),
    http.get('/api/branches', () =>
      HttpResponse.json({ items: [summaryOf(auckland)], page: 1, pageSize: 100, total: 1 }),
    ),
    http.get('/api/regions', () => HttpResponse.json([north, australia])),
  );
  return current;
}

describe('user page', () => {
  it('saves a new role and region with the version it read', async () => {
    const current = serveUser({ user: samStaff });
    const saved: { body?: unknown; ifMatch?: string | null } = {};
    server.use(
      http.put(`/api/users/${samStaff.id}`, async ({ request }) => {
        saved.ifMatch = request.headers.get('If-Match');
        saved.body = await request.json();
        current.user = { ...samStaff, ...(saved.body as object), version: 'next' };
        return HttpResponse.json(current.user);
      }),
    );
    const { user } = renderApp(`/users/${samStaff.id}`);
    await screen.findByRole('heading', { name: 'Sam Staff' });

    await user.click(screen.getByRole('combobox', { name: 'Role' }));
    await user.click(await screen.findByTitle('Region manager'));
    await user.click(await screen.findByRole('combobox', { name: 'Region' }));
    await user.click(await screen.findByTitle('North'));
    await user.click(screen.getByRole('button', { name: 'Save' }));

    await waitFor(() => expect(saved.ifMatch).toBe(`"${samStaff.version}"`));
    expect(saved.body).toEqual({
      displayName: 'Sam Staff',
      role: 'RegionManager',
      homeBranchId: null,
      regionId: north.id,
    });
  });

  it("does not offer to change an admin's own role or disable them", async () => {
    serveUser({ user: adminUser });
    renderApp(`/users/${adminUser.id}`);

    expect(await screen.findByText('You', { selector: '.ant-tag' })).toBeInTheDocument();
    expect(screen.getByRole('combobox', { name: 'Role' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Disable' })).toBeDisabled();
    expect(screen.getByText('You cannot change your own role.')).toBeInTheDocument();
  });

  it('disables a user after asking, and then offers to enable them', async () => {
    const current = serveUser({ user: samStaff });
    let disabled = 0;
    server.use(
      http.post(`/api/users/${samStaff.id}/disable`, () => {
        disabled++;
        current.user = { ...samStaff, isActive: false, version: 'next' };
        return HttpResponse.json(current.user);
      }),
    );
    const { user } = renderApp(`/users/${samStaff.id}`);
    await screen.findByRole('heading', { name: 'Sam Staff' });

    await user.click(screen.getByRole('button', { name: 'Disable' }));
    const confirm = await screen.findByRole('tooltip');
    expect(confirm).toHaveTextContent('Disable Sam Staff?');
    await user.click(within(confirm).getByRole('button', { name: 'Disable' }));

    expect(await screen.findByRole('button', { name: 'Enable' })).toBeInTheDocument();
    expect(screen.getByText('Disabled', { selector: '.ant-tag' })).toBeInTheDocument();
    expect(disabled).toBe(1);
  });

  it('sets a new password', async () => {
    serveUser({ user: { ...samStaff, isLockedOut: true } });
    const sent: { body?: unknown } = {};
    server.use(
      http.post(`/api/users/${samStaff.id}/password`, async ({ request }) => {
        sent.body = await request.json();
        return HttpResponse.json({ ...samStaff, version: 'next' });
      }),
    );
    const { user } = renderApp(`/users/${samStaff.id}`);
    expect(await screen.findByText('Locked out', { selector: '.ant-tag' })).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Set a password' }));
    const dialog = await screen.findByRole('dialog', { name: 'New password for Sam Staff' });
    await user.type(within(dialog).getByLabelText('New password'), 'Another-password-2');
    await user.click(within(dialog).getByRole('button', { name: 'Set password' }));

    expect(await screen.findByText('Sam Staff has a new password.')).toBeInTheDocument();
    expect(sent.body).toEqual({ password: 'Another-password-2' });
    await waitFor(() =>
      expect(screen.queryByText('Locked out', { selector: '.ant-tag' })).not.toBeInTheDocument(),
    );
  });

  it('turns off two-factor sign-in for a user who lost their device', async () => {
    const current = serveUser({ user: { ...samStaff, twoFactorEnabled: true } });
    let resets = 0;
    server.use(
      http.delete(`/api/users/${samStaff.id}/two-factor`, () => {
        resets++;
        current.user = { ...samStaff, twoFactorEnabled: false, version: 'next' };
        return HttpResponse.json(current.user);
      }),
    );
    const { user } = renderApp(`/users/${samStaff.id}`);
    expect(await screen.findByText('On')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Turn off two-factor sign-in' }));
    await user.click(
      within(await screen.findByRole('tooltip')).getByRole('button', { name: 'Turn off' }),
    );

    expect(await screen.findByText('Off')).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Turn off two-factor sign-in' }),
    ).not.toBeInTheDocument();
    expect(resets).toBe(1);
  });
});
