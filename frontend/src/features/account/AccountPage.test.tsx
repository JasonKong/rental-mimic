import { screen, waitFor } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { admin, aucklandStaff } from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { problem, server, signedInAs } from '../../test/server';

/** Two-factor sign-in is off; its own tests are in TwoFactorSettings.test.tsx. */
const twoFactorOff = http.get('/api/auth/two-factor', () =>
  HttpResponse.json({ enabled: false, recoveryCodesLeft: 0 }),
);

describe('account page', () => {
  it('is linked from the header and changes the password', async () => {
    const sent: { body?: unknown } = {};
    server.use(
      // An admin's home page reads nothing, so the test needs no other handlers.
      signedInAs(admin),
      twoFactorOff,
      http.put('/api/auth/password', async ({ request }) => {
        sent.body = await request.json();
        return new HttpResponse(null, { status: 204 });
      }),
    );
    const { router, user } = renderApp('/');

    await user.click(await screen.findByRole('link', { name: 'Your account' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/account'));
    expect(await screen.findByRole('heading', { name: 'Your account' })).toBeInTheDocument();
    expect(screen.getByText('admin@example.test')).toBeInTheDocument();
    await user.type(screen.getByLabelText('Current password'), 'Test-password-1');
    await user.type(screen.getByLabelText('New password'), 'Another-password-2');
    await user.type(screen.getByLabelText('New password again'), 'Another-password-2');
    await user.click(screen.getByRole('button', { name: 'Change password' }));

    expect(await screen.findByText('Your password is changed.')).toBeInTheDocument();
    expect(sent.body).toEqual({
      currentPassword: 'Test-password-1',
      newPassword: 'Another-password-2',
    });
    expect(screen.getByLabelText('Current password')).toHaveValue('');
  });

  it('shows a wrong current password on its field', async () => {
    server.use(
      signedInAs(aucklandStaff),
      twoFactorOff,
      http.put('/api/auth/password', () =>
        problem(400, 'VALIDATION_FAILED', 'One or more fields are invalid.', {
          currentPassword: ['This is not your current password.'],
        }),
      ),
    );
    const { user } = renderApp('/account');

    await user.type(await screen.findByLabelText('Current password'), 'Wrong-password-1');
    await user.type(screen.getByLabelText('New password'), 'Another-password-2');
    await user.type(screen.getByLabelText('New password again'), 'Another-password-2');
    await user.click(screen.getByRole('button', { name: 'Change password' }));

    expect(await screen.findByText('This is not your current password.')).toBeInTheDocument();
  });

  it('asks for the same new password twice before sending anything', async () => {
    let sent = 0;
    server.use(
      signedInAs(aucklandStaff),
      twoFactorOff,
      http.put('/api/auth/password', () => {
        sent++;
        return new HttpResponse(null, { status: 204 });
      }),
    );
    const { user } = renderApp('/account');

    await user.type(await screen.findByLabelText('Current password'), 'Test-password-1');
    await user.type(screen.getByLabelText('New password'), 'Another-password-2');
    await user.type(screen.getByLabelText('New password again'), 'Another-password-3');
    await user.click(screen.getByRole('button', { name: 'Change password' }));

    expect(await screen.findByText('The two passwords are not the same.')).toBeInTheDocument();
    expect(sent).toBe(0);
  });
});
