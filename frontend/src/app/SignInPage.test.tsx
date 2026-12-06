import { screen, waitFor } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { LoginRequest, MeResponse } from '../api/model';
import { admin, aucklandStaff, auckland } from '../test/fixtures';
import { renderApp } from '../test/renderApp';
import { problem, server, signedInAs } from '../test/server';

/** Signing in works for `me` with the right password and sets the session from then on. */
function acceptSignIn(me: MeResponse, password = 'Right-password-1') {
  let signedIn = false;
  server.use(
    http.post('/api/auth/login', async ({ request }) => {
      const body = (await request.json()) as LoginRequest;
      if (body.email !== me.email || body.password !== password) {
        return problem(401, 'INVALID_CREDENTIALS', 'The email or password is not right.');
      }

      signedIn = true;
      return HttpResponse.json(me);
    }),
    http.get('/api/auth/me', () =>
      signedIn ? HttpResponse.json(me) : problem(401, 'UNAUTHENTICATED', 'You are not signed in.'),
    ),
  );
}

describe('sign-in', () => {
  it('sends a signed-out user to the sign-in page', async () => {
    server.use(signedInAs(null));

    const { router } = renderApp('/');

    expect(await screen.findByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
    expect(router.state.location.pathname).toBe('/sign-in');
  });

  it('signs in and opens the page that was asked for', async () => {
    acceptSignIn(admin);
    const { router, user } = renderApp('/forbidden');

    await user.type(await screen.findByLabelText('Email'), admin.email);
    await user.type(screen.getByLabelText('Password'), 'Right-password-1');
    await user.click(screen.getByRole('button', { name: 'Sign in' }));

    expect(await screen.findByText('Not allowed')).toBeInTheDocument();
    expect(router.state.location.pathname).toBe('/forbidden');
    expect(screen.getByText(admin.displayName)).toBeInTheDocument();
  });

  it('opens the home page when nothing else was asked for', async () => {
    acceptSignIn(aucklandStaff);
    server.use(http.get(`/api/branches/${auckland.id}`, () => HttpResponse.json(auckland)));
    const { user } = renderApp('/sign-in');

    await user.type(await screen.findByLabelText('Email'), aucklandStaff.email);
    await user.type(screen.getByLabelText('Password'), 'Right-password-1');
    await user.click(screen.getByRole('button', { name: 'Sign in' }));

    expect(
      await screen.findByRole('heading', { name: `Welcome, ${aucklandStaff.displayName}` }),
    ).toBeInTheDocument();
    expect(await screen.findByText('Auckland (AKL01)')).toBeInTheDocument();
  });

  it('says so when the email or password is not right, and stays on the page', async () => {
    acceptSignIn(admin);
    const { router, user } = renderApp('/sign-in');

    await user.type(await screen.findByLabelText('Email'), admin.email);
    await user.type(screen.getByLabelText('Password'), 'Wrong-password-1');
    await user.click(screen.getByRole('button', { name: 'Sign in' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'The email or password is not right.',
    );
    expect(router.state.location.pathname).toBe('/sign-in');
  });

  it('says so when there have been too many attempts', async () => {
    server.use(
      signedInAs(null),
      http.post('/api/auth/login', () =>
        problem(
          429,
          'TOO_MANY_REQUESTS',
          'Too many sign-in attempts.',
          undefined,
          'Try again in 42 seconds.',
        ),
      ),
    );
    const { router, user } = renderApp('/sign-in');

    await user.type(await screen.findByLabelText('Email'), admin.email);
    await user.type(screen.getByLabelText('Password'), 'Right-password-1');
    await user.click(screen.getByRole('button', { name: 'Sign in' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Too many sign-in attempts.');
    expect(alert).toHaveTextContent('Try again in 42 seconds.');
    expect(router.state.location.pathname).toBe('/sign-in');
  });

  it('checks the fields before sending anything', async () => {
    let requests = 0;
    server.use(
      http.post('/api/auth/login', () => {
        requests++;
        return HttpResponse.json(admin);
      }),
    );
    const { user } = renderApp('/sign-in');

    await user.click(await screen.findByRole('button', { name: 'Sign in' }));

    expect(await screen.findByText('Enter your email address.')).toBeInTheDocument();
    expect(screen.getByText('Enter your password.')).toBeInTheDocument();
    expect(requests).toBe(0);
  });

  it('puts the server’s field errors on the fields they name', async () => {
    server.use(
      http.post('/api/auth/login', () =>
        problem(400, 'VALIDATION_FAILED', 'One or more fields are invalid.', {
          email: ['That address is not one we know how to read.'],
        }),
      ),
    );
    const { user } = renderApp('/sign-in');

    await user.type(await screen.findByLabelText('Email'), 'someone@example.test');
    await user.type(screen.getByLabelText('Password'), 'Any-password-1');
    await user.click(screen.getByRole('button', { name: 'Sign in' }));

    const message = await screen.findByText('That address is not one we know how to read.');
    await waitFor(() =>
      expect(message.closest('.ant-form-item')).toContainElement(screen.getByLabelText('Email')),
    );
  });
});
