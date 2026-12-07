import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { TwoFactorStatus } from '../../api/model';
import { aucklandStaff } from '../../test/fixtures';
import { problem, server, signedInAs } from '../../test/server';
import { renderApp } from '../../test/renderApp';

const codes = Array.from({ length: 10 }, (_, i) => `CODE${i}-ABCDE`);

/** GET /api/auth/two-factor answers with whatever `current` holds at the time. */
function serveStatus(current: { status: TwoFactorStatus }) {
  server.use(
    signedInAs(aucklandStaff),
    http.get('/api/auth/two-factor', () => HttpResponse.json(current.status)),
  );
  return current;
}

describe('two-factor sign-in on the account page', () => {
  it('turns it on with a code from the new key and shows the recovery codes once', async () => {
    const current = serveStatus({ status: { enabled: false, recoveryCodesLeft: 0 } });
    const sent: { code?: unknown } = {};
    server.use(
      http.post('/api/auth/two-factor/key', () =>
        HttpResponse.json({
          sharedKey: 'abcd efgh ijkl mnop',
          authenticatorUri: 'otpauth://totp/rental-mimic:akl.staff%40example.test?secret=ABCD',
        }),
      ),
      http.post('/api/auth/two-factor', async ({ request }) => {
        sent.code = await request.json();
        if ((sent.code as { code: string }).code !== '123456') {
          return problem(400, 'VALIDATION_FAILED', 'One or more fields are invalid.', {
            code: ['The code is not right.'],
          });
        }

        current.status = { enabled: true, recoveryCodesLeft: 10 };
        return HttpResponse.json({ recoveryCodes: codes });
      }),
    );
    const { user } = renderApp('/account');

    await user.click(await screen.findByRole('button', { name: 'Turn on two-factor sign-in' }));
    expect(await screen.findByText('abcd efgh ijkl mnop')).toBeInTheDocument();
    await user.type(screen.getByLabelText('Code'), '000000');
    await user.click(screen.getByRole('button', { name: 'Turn on' }));
    expect(await screen.findByText('The code is not right.')).toBeInTheDocument();
    await user.clear(screen.getByLabelText('Code'));
    await user.type(screen.getByLabelText('Code'), '123456');
    await user.click(screen.getByRole('button', { name: 'Turn on' }));

    const list = await screen.findByRole('list', { name: 'Recovery codes' });
    expect(within(list).getAllByRole('listitem')).toHaveLength(10);
    expect(screen.getByText('Save these recovery codes now.')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'I have saved them' }));
    expect(await screen.findByText(/On. You have 10 unused recovery codes./)).toBeInTheDocument();
    expect(screen.queryByText('CODE0-ABCDE')).not.toBeInTheDocument();
  });

  it('gets new recovery codes after asking', async () => {
    serveStatus({ status: { enabled: true, recoveryCodesLeft: 3 } });
    server.use(
      http.post('/api/auth/two-factor/recovery-codes', () =>
        HttpResponse.json({ recoveryCodes: codes }),
      ),
    );
    const { user } = renderApp('/account');

    expect(await screen.findByText(/You have 3 unused recovery codes./)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'New recovery codes' }));
    await user.click(
      within(await screen.findByRole('tooltip')).getByRole('button', { name: 'Get new codes' }),
    );

    expect(await screen.findByText('CODE9-ABCDE')).toBeInTheDocument();
  });

  it('turns it off with a code', async () => {
    const current = serveStatus({ status: { enabled: true, recoveryCodesLeft: 10 } });
    const sent: { body?: unknown } = {};
    server.use(
      http.delete('/api/auth/two-factor', async ({ request }) => {
        sent.body = await request.json();
        current.status = { enabled: false, recoveryCodesLeft: 0 };
        return new HttpResponse(null, { status: 204 });
      }),
    );
    const { user } = renderApp('/account');

    await user.click(await screen.findByRole('button', { name: 'Turn off two-factor sign-in' }));
    await user.type(screen.getByLabelText('Code from your app'), '123456');
    await user.click(screen.getByRole('button', { name: 'Turn off' }));

    expect(await screen.findByText('Two-factor sign-in is off.')).toBeInTheDocument();
    expect(sent.body).toEqual({ code: '123456' });
    await waitFor(() =>
      expect(
        screen.getByRole('button', { name: 'Turn on two-factor sign-in' }),
      ).toBeInTheDocument(),
    );
  });
});
