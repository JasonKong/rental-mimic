import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import {
  closeShopAccount,
  enableShopTwoFactor,
  getShopMe,
  newShopAuthenticatorKey,
  updateShopMe,
} from '@/api/endpoints';
import { AccountLink } from './AccountLink';
import { AccountPanel } from './AccountPanel';

const router = { replace: vi.fn(), push: vi.fn(), refresh: vi.fn() };
vi.mock('next/navigation', () => ({ useRouter: () => router, usePathname: () => '/' }));
vi.mock('@/api/endpoints', () => ({
  getShopMe: vi.fn(),
  updateShopMe: vi.fn(),
  changeShopPassword: vi.fn(),
  closeShopAccount: vi.fn(),
  shopLogout: vi.fn(),
  getShopTwoFactor: vi.fn(async () => ({
    status: 200,
    headers: new Headers(),
    data: { enabled: false, recoveryCodesLeft: 0 },
  })),
  newShopAuthenticatorKey: vi.fn(),
  enableShopTwoFactor: vi.fn(),
  disableShopTwoFactor: vi.fn(),
  renewShopRecoveryCodes: vi.fn(),
}));

const me = {
  email: 'ana@example.test',
  emailConfirmed: true,
  name: 'Totara Earthworks Ltd',
  phone: '09 555 0100',
  customerId: 7,
};

function signedIn(etag: string | null = '"AAAAAAAAB9E="') {
  vi.mocked(getShopMe).mockResolvedValue({
    status: 200,
    headers: new Headers(etag ? { ETag: etag } : {}),
    data: me,
  });
}

function signedOut() {
  vi.mocked(getShopMe).mockResolvedValue({
    status: 401,
    headers: new Headers(),
    data: { code: 'UNAUTHENTICATED', status: 401 },
  });
}

beforeEach(() => vi.clearAllMocks());

describe('AccountLink', () => {
  it('offers to sign in when nobody is signed in', async () => {
    signedOut();
    render(<AccountLink />);

    expect(await screen.findByRole('link', { name: 'Sign in' })).toHaveAttribute(
      'href',
      '/account/sign-in',
    );
    expect(getShopMe).toHaveBeenCalled();
  });

  it("shows the signed-in customer's name, linking to their account", async () => {
    signedIn();
    render(<AccountLink />);

    expect(
      await screen.findByRole('link', { name: 'Your account: Totara Earthworks Ltd' }),
    ).toHaveAttribute('href', '/account');
  });
});

describe('AccountPanel', () => {
  it('sends a signed-out visitor to sign in and back', async () => {
    signedOut();
    render(<AccountPanel confirmed={false} />);

    await vi.waitFor(() =>
      expect(router.replace).toHaveBeenCalledWith('/account/sign-in?next=%2Faccount'),
    );
  });

  it('saves the details with the version it read', async () => {
    signedIn('"v1"');
    vi.mocked(updateShopMe).mockResolvedValue({
      status: 200,
      headers: new Headers({ ETag: '"v2"' }),
      data: { ...me, name: 'Totara Earthworks Limited' },
    });
    render(<AccountPanel confirmed />);

    expect(await screen.findByRole('status')).toHaveTextContent('Your email is confirmed');
    const name = screen.getByLabelText('Name');
    expect(name).toHaveValue('Totara Earthworks Ltd');
    await userEvent.clear(name);
    await userEvent.type(name, 'Totara Earthworks Limited');
    await userEvent.click(screen.getByRole('button', { name: 'Save my details' }));

    expect(updateShopMe).toHaveBeenCalledWith(
      { name: 'Totara Earthworks Limited', phone: '09 555 0100' },
      { headers: { 'If-Match': '"v1"' } },
    );
    expect(await screen.findByText('Your details are saved.')).toBeInTheDocument();
  });

  it('says when the details changed somewhere else first', async () => {
    signedIn();
    vi.mocked(updateShopMe).mockResolvedValue({
      status: 412,
      headers: new Headers(),
      data: { code: 'STALE_VERSION', status: 412 },
    });
    render(<AccountPanel confirmed={false} />);

    await userEvent.click(await screen.findByRole('button', { name: 'Save my details' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('changed somewhere else');
  });

  it('waits for a confirmed email before the details can change', async () => {
    vi.mocked(getShopMe).mockResolvedValue({
      status: 200,
      headers: new Headers(),
      data: { ...me, emailConfirmed: false, customerId: null },
    });
    render(<AccountPanel confirmed={false} />);

    expect(await screen.findByText(/once your email is confirmed/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Save my details' })).not.toBeInTheDocument();
  });

  it('closes the account with the password, or shows why not', async () => {
    signedIn();
    vi.mocked(closeShopAccount)
      .mockResolvedValueOnce({
        status: 400,
        headers: new Headers(),
        data: {
          code: 'VALIDATION_FAILED',
          status: 400,
          errors: { password: ['This is not your password.'] },
        },
      })
      .mockResolvedValueOnce({ status: 204, headers: new Headers(), data: undefined });
    render(<AccountPanel confirmed={false} />);

    const section = within(await screen.findByRole('region', { name: 'Close your account' }));
    await userEvent.type(section.getByLabelText('Your password'), 'wrong');
    await userEvent.click(section.getByRole('button', { name: 'Close my account' }));
    expect(await section.findByText('This is not your password.')).toBeInTheDocument();

    await userEvent.click(section.getByRole('button', { name: 'Close my account' }));
    await vi.waitFor(() => expect(router.replace).toHaveBeenCalledWith('/account/closed'));
  });
});

describe('two-factor sign-in', () => {
  it('turns it on with the key and a code, and shows the recovery codes once', async () => {
    signedIn();
    const headers = new Headers();
    vi.mocked(newShopAuthenticatorKey).mockResolvedValue({
      status: 200,
      headers,
      data: { sharedKey: 'abcd efgh', authenticatorUri: 'otpauth://totp/x?secret=ABCDEFGH' },
    });
    vi.mocked(enableShopTwoFactor).mockResolvedValue({
      status: 200,
      headers,
      data: { recoveryCodes: ['AAAAA-BBBBB'] },
    });
    render(<AccountPanel confirmed={false} />);

    await userEvent.click(
      await screen.findByRole('button', { name: 'Turn on two-factor sign-in' }),
    );
    expect(await screen.findByText('abcd efgh')).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText('Code from your authenticator app'), '123456');
    await userEvent.click(screen.getByRole('button', { name: 'Turn it on' }));

    expect(await screen.findByText('AAAAA-BBBBB')).toBeInTheDocument();
    expect(enableShopTwoFactor).toHaveBeenCalledWith({ code: '123456' });
  });
});
