import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import {
  shopConfirmEmail,
  shopLogin,
  shopRegister,
  shopResendConfirmation,
  shopResetPassword,
} from '@/api/endpoints';
import { ConfirmEmail, RegisterForm, ResetForm, SignInForm } from './AuthForms';

const router = { replace: vi.fn(), push: vi.fn(), refresh: vi.fn() };
vi.mock('next/navigation', () => ({ useRouter: () => router, usePathname: () => '/account' }));
vi.mock('@/api/endpoints', () => ({
  shopLogin: vi.fn(),
  shopRegister: vi.fn(),
  shopConfirmEmail: vi.fn(),
  shopResendConfirmation: vi.fn(),
  shopForgotPassword: vi.fn(),
  shopResetPassword: vi.fn(),
}));

const headers = new Headers();
const me = {
  email: 'ana@example.test',
  emailConfirmed: true,
  name: 'Ana',
  phone: null,
  customerId: 7,
};

function validation(errors: Record<string, string[]>) {
  return {
    status: 400 as const,
    headers,
    data: { code: 'VALIDATION_FAILED', status: 400, errors },
  };
}

beforeEach(() => vi.clearAllMocks());

describe('SignInForm', () => {
  it('asks for a code once the password is right and sends it along', async () => {
    vi.mocked(shopLogin)
      .mockResolvedValueOnce({
        status: 401,
        headers,
        data: { code: 'TWO_FACTOR_REQUIRED', status: 401 },
      })
      .mockResolvedValueOnce({ status: 200, headers, data: me });
    render(<SignInForm next="/account" />);

    await userEvent.type(screen.getByLabelText('Email'), 'ana@example.test');
    await userEvent.type(screen.getByLabelText('Password'), 'Test-password-1');
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }));
    await userEvent.type(
      await screen.findByLabelText('Code from your authenticator app'),
      '123456',
    );
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }));

    expect(shopLogin).toHaveBeenLastCalledWith({
      email: 'ana@example.test',
      password: 'Test-password-1',
      code: '123456',
    });
    expect(router.replace).toHaveBeenCalledWith('/account');
  });

  it('signs in and goes where the visitor was going', async () => {
    vi.mocked(shopLogin).mockResolvedValue({ status: 200, headers, data: me });
    render(<SignInForm next="/equipment" />);

    await userEvent.type(screen.getByLabelText('Email'), 'ana@example.test');
    await userEvent.type(screen.getByLabelText('Password'), 'Test-password-1');
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }));

    expect(shopLogin).toHaveBeenCalledWith({
      email: 'ana@example.test',
      password: 'Test-password-1',
    });
    expect(router.replace).toHaveBeenCalledWith('/equipment');
  });

  it('says the email or password is not right, whichever it was', async () => {
    vi.mocked(shopLogin).mockResolvedValue({
      status: 401,
      headers,
      data: { code: 'INVALID_CREDENTIALS', status: 401 },
    });
    render(<SignInForm next="/account" />);

    await userEvent.type(screen.getByLabelText('Email'), 'ana@example.test');
    await userEvent.type(screen.getByLabelText('Password'), 'wrong');
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'The email or password is not right.',
    );
    expect(router.replace).not.toHaveBeenCalled();
  });

  it('says to wait after too many attempts', async () => {
    vi.mocked(shopLogin).mockResolvedValue({
      status: 429,
      headers,
      data: { code: 'TOO_MANY_REQUESTS', status: 429 },
    });
    render(<SignInForm next="/account" />);

    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('Too many attempts');
  });
});

describe('RegisterForm', () => {
  it('shows each field error under its field', async () => {
    vi.mocked(shopRegister).mockResolvedValue(
      validation({
        password: ["Passwords must have at least one digit ('0'-'9')."],
        phone: ['Use digits, spaces and + ( ) - only.'],
      }),
    );
    render(<RegisterForm />);

    await userEvent.type(screen.getByLabelText('Name'), 'Ana');
    await userEvent.type(screen.getByLabelText('Phone (optional)'), 'call me');
    await userEvent.click(screen.getByRole('button', { name: 'Open an account' }));

    const password = screen.getByLabelText('Password');
    expect(await screen.findByText(/at least one digit/)).toBeInTheDocument();
    expect(password).toHaveAttribute('aria-invalid', 'true');
    expect(password).toHaveAccessibleDescription(/At least 10 characters.*at least one digit/);
    expect(screen.getByLabelText('Phone (optional)')).toHaveAccessibleDescription(
      'Use digits, spaces and + ( ) - only.',
    );
    expect(screen.getByLabelText('Email')).not.toHaveAttribute('aria-invalid');
  });

  it('says to check the email, whether or not the address has an account', async () => {
    vi.mocked(shopRegister).mockResolvedValue({ status: 202, headers, data: undefined });
    render(<RegisterForm />);

    await userEvent.type(screen.getByLabelText('Name'), 'Ana');
    await userEvent.type(screen.getByLabelText('Email'), 'ana@example.test');
    await userEvent.type(screen.getByLabelText('Password'), 'Test-password-1');
    await userEvent.click(screen.getByRole('button', { name: 'Open an account' }));

    expect(await screen.findByRole('status')).toHaveTextContent('Check your email');
    expect(shopRegister).toHaveBeenCalledWith({
      name: 'Ana',
      email: 'ana@example.test',
      phone: null,
      password: 'Test-password-1',
    });
  });
});

describe('ConfirmEmail', () => {
  it('confirms on a click, not as the page opens, then goes to the account', async () => {
    vi.mocked(shopConfirmEmail).mockResolvedValue({ status: 200, headers, data: me });
    render(<ConfirmEmail id={7} token="abc" />);

    expect(shopConfirmEmail).not.toHaveBeenCalled();
    await userEvent.click(screen.getByRole('button', { name: 'Confirm my email' }));

    expect(shopConfirmEmail).toHaveBeenCalledWith({ id: 7, token: 'abc' });
    expect(router.replace).toHaveBeenCalledWith('/account?confirmed=1');
  });

  it('offers a new link when the link has expired or was used', async () => {
    vi.mocked(shopConfirmEmail).mockResolvedValue({
      status: 400,
      headers,
      data: { code: 'TOKEN_INVALID', status: 400 },
    });
    vi.mocked(shopResendConfirmation).mockResolvedValue({ status: 202, headers, data: undefined });
    render(<ConfirmEmail id={7} token="abc" />);

    await userEvent.click(screen.getByRole('button', { name: 'Confirm my email' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('expired or has already been used');
    await userEvent.type(screen.getByLabelText('Email'), 'ana@example.test');
    await userEvent.click(screen.getByRole('button', { name: 'Send a new link' }));

    expect(shopResendConfirmation).toHaveBeenCalledWith({ email: 'ana@example.test' });
    expect(await screen.findByRole('status')).toHaveTextContent('a new link is on its way');
  });

  it('treats a link without its id or token as a used one', () => {
    render(<ConfirmEmail id={7} />);

    expect(screen.getByRole('alert')).toHaveTextContent('expired or has already been used');
    expect(screen.queryByRole('button', { name: 'Confirm my email' })).not.toBeInTheDocument();
  });
});

describe('ResetForm', () => {
  it('sets the new password and sends the visitor to sign in', async () => {
    vi.mocked(shopResetPassword).mockResolvedValue({ status: 204, headers, data: undefined });
    render(<ResetForm id={7} token="abc" />);

    await userEvent.type(screen.getByLabelText('New password'), 'A-new-password-2027');
    await userEvent.click(screen.getByRole('button', { name: 'Set my new password' }));

    expect(shopResetPassword).toHaveBeenCalledWith({
      id: 7,
      token: 'abc',
      password: 'A-new-password-2027',
    });
    expect(await screen.findByRole('status')).toHaveTextContent('Your password is changed');
    expect(screen.getByRole('link', { name: 'Sign in with your new password' })).toHaveAttribute(
      'href',
      '/account/sign-in',
    );
  });

  it('shows a weak password under its field and keeps the form', async () => {
    vi.mocked(shopResetPassword).mockResolvedValue(
      validation({ password: ['Passwords must be at least 10 characters.'] }),
    );
    render(<ResetForm id={7} token="abc" />);

    await userEvent.type(screen.getByLabelText('New password'), 'short');
    await userEvent.click(screen.getByRole('button', { name: 'Set my new password' }));

    expect(
      await screen.findByText('Passwords must be at least 10 characters.'),
    ).toBeInTheDocument();
    expect(screen.getByLabelText('New password')).toHaveAttribute('aria-invalid', 'true');
  });

  it('points to a new link when the link has expired or was used', async () => {
    vi.mocked(shopResetPassword).mockResolvedValue({
      status: 400,
      headers,
      data: { code: 'TOKEN_INVALID', status: 400 },
    });
    render(<ResetForm id={7} token="abc" />);

    await userEvent.type(screen.getByLabelText('New password'), 'A-new-password-2027');
    await userEvent.click(screen.getByRole('button', { name: 'Set my new password' }));

    expect(await screen.findByRole('link', { name: 'Ask for a new link' })).toHaveAttribute(
      'href',
      '/account/forgot',
    );
  });
});
