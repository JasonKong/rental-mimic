import { act, screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import {
  admin,
  aucklandStaff,
  categoryTree,
  compactLoader,
  miniExcavator,
  productSummaryOf,
} from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { server, signedInAs } from '../../test/server';

/** The category tree, and products answering every query with two items of a longer list. */
function serveCatalogue() {
  const requests: URLSearchParams[] = [];
  server.use(
    http.get('/api/categories', () => HttpResponse.json(categoryTree)),
    http.get('/api/products', ({ request }) => {
      const params = new URL(request.url).searchParams;
      requests.push(params);
      return HttpResponse.json({
        items: [productSummaryOf(miniExcavator), compactLoader],
        page: Number(params.get('page')),
        pageSize: Number(params.get('pageSize')),
        total: 45,
      });
    }),
  );
  return requests;
}

const lastQuery = (requests: URLSearchParams[]) => Object.fromEntries(requests.at(-1) ?? []);

describe('catalogue browser', () => {
  it('asks for the category, search, status, sort and page in the URL', async () => {
    server.use(signedInAs(aucklandStaff));
    const requests = serveCatalogue();

    renderApp('/catalogue?categoryId=21&q=exc&active=true&sort=-sku&page=2');

    expect(await screen.findByRole('link', { name: 'EXC-17' })).toHaveAttribute(
      'href',
      `/catalogue/products/${miniExcavator.id}`,
    );
    expect(lastQuery(requests)).toEqual({
      categoryId: '21',
      q: 'exc',
      active: 'true',
      sort: '-sku',
      page: '2',
      pageSize: '20',
    });
    expect(screen.getByLabelText('Search products')).toHaveValue('exc');
    expect(screen.getByRole('columnheader', { name: /SKU/ })).toHaveAttribute(
      'aria-sort',
      'descending',
    );
    expect(await screen.findByText('Excavators (2)')).toBeInTheDocument();
    expect(screen.getByText('Inactive', { selector: '.ant-tag' })).toBeInTheDocument();
  });

  it('picks a category from the tree and starts at page 1', async () => {
    server.use(signedInAs(aucklandStaff));
    const requests = serveCatalogue();
    const { router, user } = renderApp('/catalogue?page=3');
    await screen.findByRole('link', { name: 'EXC-17' });

    await user.click(await screen.findByText('Earthmoving (3)'));
    await waitFor(() => expect(router.state.location.search).toBe('?categoryId=20'));
    await waitFor(() =>
      expect(lastQuery(requests)).toEqual({ categoryId: '20', page: '1', pageSize: '20' }),
    );

    await user.click(screen.getByText('All categories'));
    await waitFor(() => expect(router.state.location.search).toBe(''));
  });

  it('searches once the user stops typing, and follows the URL back', async () => {
    server.use(signedInAs(aucklandStaff));
    const requests = serveCatalogue();
    const { router, user } = renderApp('/catalogue?page=2');
    await screen.findByRole('link', { name: 'EXC-17' });

    await user.type(screen.getByLabelText('Search products'), 'loa');

    await waitFor(() => expect(router.state.location.search).toBe('?q=loa'));
    await waitFor(() =>
      expect(lastQuery(requests)).toEqual({ q: 'loa', page: '1', pageSize: '20' }),
    );
    expect(requests.map((params) => params.get('q')).filter(Boolean)).toEqual(['loa']);

    await act(() => router.navigate(-1));

    expect(router.state.location.search).toBe('?page=2');
    expect(screen.getByLabelText('Search products')).toHaveValue('');
  });

  it('sorts by SKU or name on the server through the URL', async () => {
    server.use(signedInAs(aucklandStaff));
    const requests = serveCatalogue();
    const { router, user } = renderApp('/catalogue');
    await screen.findByRole('link', { name: 'EXC-17' });
    expect(screen.getByRole('columnheader', { name: /Name/ })).toHaveAttribute(
      'aria-sort',
      'ascending',
    );

    await user.click(screen.getByRole('columnheader', { name: /SKU/ }));
    await waitFor(() => expect(router.state.location.search).toBe('?sort=sku'));
    await user.click(screen.getByRole('columnheader', { name: /SKU/ }));
    await waitFor(() => expect(router.state.location.search).toBe('?sort=-sku'));
    await waitFor(() => expect(lastQuery(requests)).toMatchObject({ sort: '-sku' }));

    await user.click(screen.getByRole('columnheader', { name: /Name/ }));
    await waitFor(() => expect(router.state.location.search).toBe(''));
    // Back to the default, which is already in the cache.
    await waitFor(() =>
      expect(screen.getByRole('columnheader', { name: /Name/ })).toHaveAttribute(
        'aria-sort',
        'ascending',
      ),
    );
    expect(screen.getByRole('columnheader', { name: /SKU/ })).not.toHaveAttribute('aria-sort');
  });

  it('keeps the page in the URL', async () => {
    server.use(signedInAs(aucklandStaff));
    const requests = serveCatalogue();
    const { router, user } = renderApp('/catalogue?sort=sku');
    await screen.findByRole('link', { name: 'EXC-17' });

    await user.click(screen.getByRole('button', { name: 'Page 3' }));

    await waitFor(() => expect(router.state.location.search).toBe('?sort=sku&page=3'));
    await waitFor(() => expect(lastQuery(requests)).toMatchObject({ sort: 'sku', page: '3' }));
  });

  it('offers new products and category management to admins only', async () => {
    server.use(signedInAs(admin));
    serveCatalogue();
    renderApp('/catalogue');

    expect(await screen.findByRole('link', { name: /New product/ })).toHaveAttribute(
      'href',
      '/catalogue/products/new',
    );
    expect(screen.getByRole('link', { name: /Manage/ })).toHaveAttribute(
      'href',
      '/catalogue/categories',
    );
  });

  it('shows staff the catalogue without changes to make', async () => {
    server.use(signedInAs(aucklandStaff));
    serveCatalogue();
    renderApp('/catalogue');

    const table = await screen.findByRole('table');
    expect(await within(table).findByText('Mini excavator')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: /New product/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('link', { name: /Manage/ })).not.toBeInTheDocument();
  });
});
