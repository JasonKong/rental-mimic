import { act, screen, waitFor } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import {
  admin,
  auckland,
  aucklandExcavator,
  aucklandStaff,
  assetSummaryOf,
  hamilton,
  miniExcavator,
  productSummaryOf,
  summaryOf,
} from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { server, signedInAs } from '../../test/server';

/** Assets, branches and products for the filters; every asset request is recorded. */
function serveAssets() {
  const requests: URLSearchParams[] = [];
  server.use(
    http.get('/api/branches', () =>
      HttpResponse.json({
        items: [summaryOf(auckland), hamilton],
        page: 1,
        pageSize: 100,
        total: 2,
      }),
    ),
    http.get('/api/products', () =>
      HttpResponse.json({
        items: [productSummaryOf(miniExcavator)],
        page: 1,
        pageSize: 20,
        total: 1,
      }),
    ),
    http.get(`/api/products/${miniExcavator.id}`, () => HttpResponse.json(miniExcavator)),
    http.get('/api/assets', ({ request }) => {
      const params = new URL(request.url).searchParams;
      requests.push(params);
      return HttpResponse.json({
        items: [
          assetSummaryOf(aucklandExcavator),
          {
            ...assetSummaryOf(aucklandExcavator),
            id: 71,
            assetTag: 'EXC-0002',
            status: 'UnderRepair',
          },
        ],
        page: Number(params.get('page')),
        pageSize: Number(params.get('pageSize')),
        total: 60,
      });
    }),
  );
  return requests;
}

const lastQuery = (requests: URLSearchParams[]) => Object.fromEntries(requests.at(-1) ?? []);

describe('asset list', () => {
  it('asks for the filters in the URL and shows the chosen product by name', async () => {
    server.use(signedInAs(aucklandStaff));
    const requests = serveAssets();

    renderApp(
      `/assets?productId=${miniExcavator.id}&branchId=${auckland.id}&status=UnderRepair&q=exc&page=2`,
    );

    expect(await screen.findByRole('link', { name: 'EXC-0001' })).toHaveAttribute(
      'href',
      `/assets/${aucklandExcavator.id}`,
    );
    expect(lastQuery(requests)).toEqual({
      productId: String(miniExcavator.id),
      branchId: String(auckland.id),
      status: 'UnderRepair',
      q: 'exc',
      page: '2',
      pageSize: '20',
    });
    expect(await screen.findByTitle('EXC-17 Mini excavator')).toBeInTheDocument();
    expect(await screen.findByTitle('AKL01 Auckland')).toBeInTheDocument();
    expect(screen.getByText('Under repair', { selector: '.ant-tag' })).toBeInTheDocument();
  });

  it('filters by status and branch through the URL, starting at page 1', async () => {
    server.use(signedInAs(aucklandStaff));
    const requests = serveAssets();
    const { router, user } = renderApp('/assets?page=3');
    await screen.findByRole('link', { name: 'EXC-0001' });

    await user.click(screen.getByRole('combobox', { name: 'Status' }));
    await user.click(await screen.findByTitle('Retired'));
    await waitFor(() => expect(router.state.location.search).toBe('?status=Retired'));

    await user.click(screen.getByRole('combobox', { name: 'Branch' }));
    await user.click(await screen.findByTitle('HLZ01 Hamilton'));
    await waitFor(() =>
      expect(router.state.location.search).toBe(`?branchId=${hamilton.id}&status=Retired`),
    );
    await waitFor(() =>
      expect(lastQuery(requests)).toEqual({
        branchId: String(hamilton.id),
        status: 'Retired',
        page: '1',
        pageSize: '20',
      }),
    );
  });

  it('picks a product by searching for it', async () => {
    server.use(signedInAs(aucklandStaff));
    const requests = serveAssets();
    const productSearches: (string | null)[] = [];
    server.use(
      http.get('/api/products', ({ request }) => {
        productSearches.push(new URL(request.url).searchParams.get('q'));
        return HttpResponse.json({
          items: [productSummaryOf(miniExcavator)],
          page: 1,
          pageSize: 20,
          total: 1,
        });
      }),
    );
    const { router, user } = renderApp('/assets');
    await screen.findByRole('link', { name: 'EXC-0001' });

    await user.type(screen.getByRole('combobox', { name: 'Product' }), 'mini');
    await user.click(await screen.findByTitle('EXC-17 Mini excavator'));

    await waitFor(() =>
      expect(router.state.location.search).toBe(`?productId=${miniExcavator.id}`),
    );
    expect(productSearches).toContain('mini');
    await waitFor(() =>
      expect(lastQuery(requests)).toMatchObject({ productId: String(miniExcavator.id) }),
    );
  });

  it('searches tags and serial numbers once the user stops typing', async () => {
    server.use(signedInAs(aucklandStaff));
    serveAssets();
    const { router, user } = renderApp('/assets?status=InService');
    await screen.findByRole('link', { name: 'EXC-0001' });

    await user.type(screen.getByLabelText('Search assets'), 'me17');
    await waitFor(() => expect(router.state.location.search).toBe('?status=InService&q=me17'));

    await act(() => router.navigate(-1));
    expect(screen.getByLabelText('Search assets')).toHaveValue('');
  });

  it('offers new assets to admins only', async () => {
    server.use(signedInAs(admin));
    serveAssets();
    renderApp('/assets');

    expect(await screen.findByRole('link', { name: /New asset/ })).toHaveAttribute(
      'href',
      '/assets/new',
    );
  });
});
