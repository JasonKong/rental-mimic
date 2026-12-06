import { act, screen, waitFor } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { BranchSummary } from '../../api/model';
import {
  admin,
  auckland,
  aucklandStaff,
  australia,
  hamilton,
  north,
  summaryOf,
} from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { server, signedInAs } from '../../test/server';

/**
 * GET /api/branches answers with `items` and a `total` larger than one page, so the table
 * pages on the server, and records the query string of every request.
 */
function serveBranches(items: BranchSummary[] = [summaryOf(auckland), hamilton], total = 45) {
  const requests: URLSearchParams[] = [];
  server.use(
    http.get('/api/regions', () => HttpResponse.json([north, australia])),
    http.get('/api/branches', ({ request }) => {
      const params = new URL(request.url).searchParams;
      requests.push(params);
      return HttpResponse.json({
        items,
        page: Number(params.get('page')),
        pageSize: Number(params.get('pageSize')),
        total,
      });
    }),
  );
  return requests;
}

const lastQuery = (requests: URLSearchParams[]) => Object.fromEntries(requests.at(-1) ?? []);

describe('branch list', () => {
  it('asks for the search, filters and page in the URL', async () => {
    server.use(signedInAs(admin));
    const requests = serveBranches();

    renderApp('/branches?q=akl&regionId=1&active=false&page=2');

    expect(await screen.findByRole('link', { name: 'AKL01' })).toHaveAttribute(
      'href',
      `/branches/${auckland.id}`,
    );
    expect(lastQuery(requests)).toEqual({
      q: 'akl',
      regionId: '1',
      active: 'false',
      page: '2',
      pageSize: '20',
    });
    expect(screen.getByLabelText('Search branches')).toHaveValue('akl');
    expect(screen.getByText('Inactive', { selector: '.ant-tag' })).toBeInTheDocument();
  });

  it('puts a new search in the URL, starts at page 1, and goes back to the last one', async () => {
    server.use(signedInAs(admin));
    const requests = serveBranches();
    const { router, user } = renderApp('/branches?page=3');
    await screen.findByRole('link', { name: 'AKL01' });

    await user.type(screen.getByLabelText('Search branches'), 'ham{Enter}');

    await waitFor(() => expect(router.state.location.search).toBe('?q=ham'));
    await waitFor(() =>
      expect(lastQuery(requests)).toEqual({ q: 'ham', page: '1', pageSize: '20' }),
    );

    await act(() => router.navigate(-1));

    expect(router.state.location.search).toBe('?page=3');
    expect(screen.getByLabelText('Search branches')).toHaveValue('');
  });

  it('filters by region and status through the URL', async () => {
    server.use(signedInAs(admin));
    const requests = serveBranches();
    const { router, user } = renderApp('/branches?page=2');
    await screen.findByRole('link', { name: 'AKL01' });

    await user.click(screen.getByRole('combobox', { name: 'Region' }));
    await user.click(await screen.findByTitle(australia.name));
    await waitFor(() => expect(router.state.location.search).toBe('?regionId=4'));

    await user.click(screen.getByRole('combobox', { name: 'Status' }));
    await user.click(await screen.findByTitle('Inactive'));
    await waitFor(() => expect(router.state.location.search).toBe('?regionId=4&active=false'));
    await waitFor(() =>
      expect(lastQuery(requests)).toEqual({
        regionId: '4',
        active: 'false',
        page: '1',
        pageSize: '20',
      }),
    );
  });

  it('keeps the page in the URL', async () => {
    server.use(signedInAs(aucklandStaff));
    const requests = serveBranches();
    const { router, user } = renderApp('/branches?q=a');
    await screen.findByRole('link', { name: 'AKL01' });

    await user.click(screen.getByRole('button', { name: 'Page 3' }));

    await waitFor(() => expect(router.state.location.search).toBe('?q=a&page=3'));
    await waitFor(() => expect(lastQuery(requests)).toMatchObject({ q: 'a', page: '3' }));
  });

  it('offers a new branch to admins only', async () => {
    server.use(signedInAs(admin));
    serveBranches();
    renderApp('/branches');
    expect(await screen.findByRole('button', { name: /New branch/ })).toBeInTheDocument();
  });

  it('offers no new branch to staff', async () => {
    server.use(signedInAs(aucklandStaff));
    serveBranches();
    renderApp('/branches');
    await screen.findByRole('link', { name: 'AKL01' });
    expect(screen.queryByRole('button', { name: /New branch/ })).not.toBeInTheDocument();
  });
});
