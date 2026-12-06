import { screen } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { admin, north, northManager } from '../test/fixtures';
import { renderApp } from '../test/renderApp';
import { server, signedInAs } from '../test/server';

describe('app shell', () => {
  it('shows the signed-in user, their role and their scope', async () => {
    server.use(
      signedInAs(northManager),
      http.get(`/api/regions/${north.id}`, () => HttpResponse.json(north)),
    );

    renderApp('/');

    expect(await screen.findByText(northManager.displayName)).toBeInTheDocument();
    expect(screen.getAllByText('Region manager').length).toBeGreaterThan(0);
    expect(await screen.findByText('Branches in North')).toBeInTheDocument();
  });

  it('signs out and returns to the sign-in page', async () => {
    let signedIn = true;
    server.use(
      http.get('/api/auth/me', () =>
        signedIn ? HttpResponse.json(admin) : new HttpResponse(null, { status: 401 }),
      ),
      http.post('/api/auth/logout', () => {
        signedIn = false;
        return new HttpResponse(null, { status: 204 });
      }),
    );
    const { router, user } = renderApp('/');

    await user.click(await screen.findByRole('button', { name: /sign out/i }));

    expect(await screen.findByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
    expect(router.state.location.pathname).toBe('/sign-in');
    expect(signedIn).toBe(false);
  });

  it('shows a 404 page for an address that does not exist', async () => {
    server.use(signedInAs(admin));

    renderApp('/no/such/page');

    expect(await screen.findByText('Not found')).toBeInTheDocument();
    expect(screen.getByText(admin.displayName)).toBeInTheDocument();
  });
});
