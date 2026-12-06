import { act, screen, waitFor } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { CustomerSummary } from '../../api/model';
import { anaLee, aucklandStaff, customerSummaryOf, harbourBuilders } from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { server, signedInAs } from '../../test/server';

/**
 * GET /api/customers answers with `items` and a `total` larger than one page, so the table
 * pages on the server, and records the query string of every request.
 */
function serveCustomers(
  items: CustomerSummary[] = [customerSummaryOf(harbourBuilders), anaLee],
  total = 48,
) {
  const requests: URLSearchParams[] = [];
  server.use(
    http.get('/api/customers', ({ request }) => {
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

describe('customer list', () => {
  it('asks for the search, type, status, sort and page in the URL', async () => {
    server.use(signedInAs(aucklandStaff));
    const requests = serveCustomers();

    renderApp('/customers?q=lee&type=WalkIn&active=false&sort=-code&page=2');

    expect(await screen.findByRole('link', { name: 'CUS-00042' })).toHaveAttribute(
      'href',
      `/customers/${harbourBuilders.id}`,
    );
    expect(lastQuery(requests)).toEqual({
      q: 'lee',
      type: 'WalkIn',
      active: 'false',
      sort: '-code',
      page: '2',
      pageSize: '20',
    });
    expect(screen.getByLabelText('Search customers')).toHaveValue('lee');
    expect(screen.getByRole('columnheader', { name: /Code/ })).toHaveAttribute(
      'aria-sort',
      'descending',
    );
    expect(screen.getByRole('cell', { name: '12.5%' })).toBeInTheDocument();
    expect(screen.getByRole('cell', { name: 'Walk-in' })).toBeInTheDocument();
    expect(screen.getByText('Inactive', { selector: '.ant-tag' })).toBeInTheDocument();
    expect(screen.getByText('48 customers')).toBeInTheDocument();
  });

  it('puts a search in the URL, starts at page 1, and goes back to the last one', async () => {
    server.use(signedInAs(aucklandStaff));
    const requests = serveCustomers();
    const { router, user } = renderApp('/customers?page=3');
    await screen.findByRole('link', { name: 'CUS-00042' });

    await user.type(screen.getByLabelText('Search customers'), 'harbour{Enter}');

    await waitFor(() => expect(router.state.location.search).toBe('?q=harbour'));
    await waitFor(() =>
      expect(lastQuery(requests)).toEqual({ q: 'harbour', page: '1', pageSize: '20' }),
    );

    await act(() => router.navigate(-1));

    expect(router.state.location.search).toBe('?page=3');
    await waitFor(() => expect(screen.getByLabelText('Search customers')).toHaveValue(''));
  });

  it('filters by type and status through the URL', async () => {
    server.use(signedInAs(aucklandStaff));
    const requests = serveCustomers();
    const { router, user } = renderApp('/customers?page=2');
    await screen.findByRole('link', { name: 'CUS-00042' });

    await user.click(screen.getByRole('combobox', { name: 'Type' }));
    await user.click(await screen.findByTitle('Account'));
    await waitFor(() => expect(router.state.location.search).toBe('?type=Account'));

    await user.click(screen.getByRole('combobox', { name: 'Status' }));
    await user.click(await screen.findByTitle('Active'));
    await waitFor(() => expect(router.state.location.search).toBe('?type=Account&active=true'));
    await waitFor(() =>
      expect(lastQuery(requests)).toEqual({
        type: 'Account',
        active: 'true',
        page: '1',
        pageSize: '20',
      }),
    );
  });

  it('sorts by code or name on the server through the URL', async () => {
    server.use(signedInAs(aucklandStaff));
    const requests = serveCustomers();
    const { router, user } = renderApp('/customers?page=2');
    await screen.findByRole('link', { name: 'CUS-00042' });
    expect(screen.getByRole('columnheader', { name: /Name/ })).toHaveAttribute(
      'aria-sort',
      'ascending',
    );

    await user.click(screen.getByRole('columnheader', { name: /Code/ }));
    await waitFor(() => expect(router.state.location.search).toBe('?sort=code'));
    await waitFor(() => expect(lastQuery(requests)).toMatchObject({ sort: 'code', page: '1' }));

    await user.click(screen.getByRole('columnheader', { name: /Code/ }));
    await waitFor(() => expect(router.state.location.search).toBe('?sort=-code'));

    await user.click(screen.getByRole('columnheader', { name: /Name/ }));
    await waitFor(() => expect(router.state.location.search).toBe(''));
  });

  it('keeps the page in the URL', async () => {
    server.use(signedInAs(aucklandStaff));
    const requests = serveCustomers();
    const { router, user } = renderApp('/customers?type=Account');
    await screen.findByRole('link', { name: 'CUS-00042' });

    await user.click(screen.getByRole('button', { name: 'Page 3' }));

    await waitFor(() => expect(router.state.location.search).toBe('?type=Account&page=3'));
    await waitFor(() => expect(lastQuery(requests)).toMatchObject({ type: 'Account', page: '3' }));
  });

  it('offers every signed-in user a new customer', async () => {
    server.use(signedInAs(aucklandStaff));
    serveCustomers();
    const { router, user } = renderApp('/customers');

    await user.click(await screen.findByRole('button', { name: /New customer/ }));

    // The form's code loads on the first visit, then the page changes.
    expect(await screen.findByRole('heading', { name: 'New customer' })).toBeInTheDocument();
    expect(router.state.location.pathname).toBe('/customers/new');
  });

  it('says when nothing matches', async () => {
    server.use(signedInAs(aucklandStaff));
    serveCustomers([], 0);
    renderApp('/customers?q=nobody');
    expect(await screen.findByText('No customers match.')).toBeInTheDocument();
  });
});
