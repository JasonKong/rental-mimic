import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { CreateUserRequest, UserSummary } from '../../api/model';
import { admin, auckland, aucklandStaff, australia, north, summaryOf } from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { problem, server, signedInAs } from '../../test/server';
import { noaManager, samStaff, userSummaryOf } from './userTestData';

/** GET /api/users answers with `items` and records the query string of every request. */
function serveUsers(items: UserSummary[] = [noaManager, userSummaryOf(samStaff)]) {
  const requests: URLSearchParams[] = [];
  server.use(
    http.get('/api/users', ({ request }) => {
      const params = new URL(request.url).searchParams;
      requests.push(params);
      return HttpResponse.json({
        items,
        page: Number(params.get('page')),
        pageSize: Number(params.get('pageSize')),
        total: items.length,
      });
    }),
    http.get('/api/branches', () =>
      HttpResponse.json({ items: [summaryOf(auckland)], page: 1, pageSize: 100, total: 1 }),
    ),
    http.get('/api/regions', () => HttpResponse.json([north, australia])),
  );
  return requests;
}

const lastQuery = (requests: URLSearchParams[]) => Object.fromEntries(requests.at(-1) ?? []);

describe('user list', () => {
  it('asks for the search and filters in the URL and shows where each user works', async () => {
    server.use(signedInAs(admin));
    const requests = serveUsers();

    renderApp('/users?q=no&role=RegionManager&active=false');

    expect(await screen.findByRole('link', { name: 'Noa North' })).toHaveAttribute(
      'href',
      `/users/${noaManager.id}`,
    );
    expect(lastQuery(requests)).toEqual({
      q: 'no',
      role: 'RegionManager',
      active: 'false',
      page: '1',
      pageSize: '20',
    });
    const [, noa, sam] = screen.getAllByRole('row');
    expect(noa).toHaveTextContent(
      'Noa Northnorth.manager@example.testRegion managerNorthDisabledTwo-factor',
    );
    expect(sam).toHaveTextContent('Sam Staffakl.staff@example.testStaffAKL01Active');
  });

  it('is for admins only, and only admins see it in the navigation', async () => {
    server.use(signedInAs(aucklandStaff));
    serveUsers();

    renderApp('/users');

    expect(await screen.findByText('Not allowed')).toBeInTheDocument();
    const navigation = screen.getByRole('menu', { name: 'Main navigation' });
    expect(within(navigation).queryByText('Users')).not.toBeInTheDocument();
  });

  it('creates a staff member at a home branch and opens their page', async () => {
    const sent: { body?: CreateUserRequest } = {};
    server.use(
      signedInAs(admin),
      http.post('/api/users', async ({ request }) => {
        sent.body = (await request.json()) as CreateUserRequest;
        return HttpResponse.json(
          { ...samStaff, id: 30, displayName: 'Mere Tane' },
          { status: 201 },
        );
      }),
      http.get('/api/users/30', () =>
        HttpResponse.json({ ...samStaff, id: 30, displayName: 'Mere Tane' }),
      ),
    );
    serveUsers();
    const { router, user } = renderApp('/users');
    await screen.findByRole('link', { name: 'Noa North' });

    await user.click(screen.getByRole('button', { name: /New user/ }));
    // The modal's title id is the tests' fixed useId, which the filters' selects share.
    const dialog = await screen.findByRole('dialog');
    expect(dialog).toHaveTextContent('New user');
    await user.type(within(dialog).getByLabelText('Name'), 'Mere Tane');
    await user.type(within(dialog).getByLabelText('Email'), 'mere@example.test');
    await user.click(within(dialog).getByRole('combobox', { name: 'Role' }));
    await user.click(await screen.findByTitle('Staff'));
    await user.click(await within(dialog).findByRole('combobox', { name: 'Home branch' }));
    await user.click(await screen.findByTitle('AKL01 Auckland'));
    await user.type(within(dialog).getByLabelText('First password'), 'Long-enough-1');
    await user.click(within(dialog).getByRole('button', { name: 'Create' }));

    await waitFor(() => expect(router.state.location.pathname).toBe('/users/30'));
    expect(sent.body).toEqual({
      email: 'mere@example.test',
      displayName: 'Mere Tane',
      role: 'Staff',
      password: 'Long-enough-1',
      homeBranchId: auckland.id,
      regionId: null,
    });
  });

  it('shows a taken email on its field', async () => {
    server.use(
      signedInAs(admin),
      http.post('/api/users', () =>
        problem(400, 'VALIDATION_FAILED', 'One or more fields are invalid.', {
          email: ['Another user has this email address.'],
        }),
      ),
    );
    serveUsers();
    const { user } = renderApp('/users');
    await screen.findByRole('link', { name: 'Noa North' });

    await user.click(screen.getByRole('button', { name: /New user/ }));
    // The modal's title id is the tests' fixed useId, which the filters' selects share.
    const dialog = await screen.findByRole('dialog');
    expect(dialog).toHaveTextContent('New user');
    await user.type(within(dialog).getByLabelText('Name'), 'Sam Again');
    await user.type(within(dialog).getByLabelText('Email'), 'akl.staff@example.test');
    await user.click(within(dialog).getByRole('combobox', { name: 'Role' }));
    await user.click(await screen.findByTitle('Admin'));
    await user.type(within(dialog).getByLabelText('First password'), 'Long-enough-1');
    await user.click(within(dialog).getByRole('button', { name: 'Create' }));

    expect(
      await within(dialog).findByText('Another user has this email address.'),
    ).toBeInTheDocument();
  });
});
