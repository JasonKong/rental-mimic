import { screen } from '@testing-library/react';
import { http } from 'msw';
import { describe, expect, it } from 'vitest';
import { aucklandStaff, auckland } from '../test/fixtures';
import { renderApp } from '../test/renderApp';
import { problem, server, signedInAs } from '../test/server';

describe('the one error handler', () => {
  it('shows an error no page handles as a notification', async () => {
    server.use(
      signedInAs(aucklandStaff),
      http.get(`/api/branches/${auckland.id}`, () =>
        problem(500, 'INTERNAL_ERROR', 'Something went wrong on the server.'),
      ),
    );

    renderApp('/');

    expect(await screen.findByText('Something went wrong on the server.')).toBeInTheDocument();
    expect(
      screen.getByRole('heading', { name: `Welcome, ${aucklandStaff.displayName}` }),
    ).toBeInTheDocument();
  });

  it('sends the user to sign in when the session ends, then back to where they were', async () => {
    server.use(
      signedInAs(aucklandStaff),
      http.get(`/api/branches/${auckland.id}`, () =>
        problem(401, 'UNAUTHENTICATED', 'You are not signed in.'),
      ),
    );

    const { router } = renderApp('/');

    expect(await screen.findByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
    expect(router.state.location.pathname).toBe('/sign-in');
    expect((router.state.location.state as { from?: { pathname: string } }).from?.pathname).toBe(
      '/',
    );
  });
});
