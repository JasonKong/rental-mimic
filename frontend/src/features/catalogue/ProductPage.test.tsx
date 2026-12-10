import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { BranchStock, ProductResponse } from '../../api/model';
import {
  admin,
  auckland,
  aucklandStaff,
  categoryTree,
  miniExcavator,
  northManager,
} from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { problem, server, signedInAs } from '../../test/server';

const stock: BranchStock[] = [
  {
    branchId: auckland.id,
    branchCode: 'AKL01',
    branchName: 'Auckland',
    inService: 3,
    underRepair: 1,
    retired: 0,
  },
  {
    branchId: 13,
    branchCode: 'SYD01',
    branchName: 'Sydney',
    inService: 2,
    underRepair: 0,
    retired: 1,
  },
];

/** GET /api/products/50 answers with whatever `current` holds at the time. */
function serveMini(current: { product: ProductResponse } = { product: miniExcavator }) {
  server.use(
    http.get(`/api/products/${miniExcavator.id}`, () => HttpResponse.json(current.product)),
    http.get(`/api/products/${miniExcavator.id}/stock`, () => HttpResponse.json(stock)),
    http.get('/api/categories', () => HttpResponse.json(categoryTree)),
  );
  return current;
}

describe('product page', () => {
  it.each([
    ['staff', aucklandStaff],
    ['a region manager', northManager],
  ])('shows %s the details and specifications without a form', async (_, me) => {
    serveMini();
    server.use(signedInAs(me));
    renderApp(`/catalogue/products/${miniExcavator.id}`);

    expect(
      await screen.findByRole('heading', { name: 'EXC-17 Mini excavator' }),
    ).toBeInTheDocument();
    expect(screen.getAllByText('Earthmoving › Excavators').length).toBeGreaterThan(0);
    expect(screen.getByText('1 h 30 min')).toBeInTheDocument();
    expect(screen.getByText('Operating weight')).toBeInTheDocument();
    expect(screen.getByText('1.7 t')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Save' })).not.toBeInTheDocument();
  });

  it('shows the stock at each branch with totals, with the tab in the URL', async () => {
    serveMini();
    server.use(signedInAs(aucklandStaff));
    const { router, user } = renderApp(`/catalogue/products/${miniExcavator.id}`);

    await user.click(await screen.findByRole('tab', { name: 'Stock' }));

    await waitFor(() => expect(router.state.location.search).toBe('?tab=stock'));
    const rows = await screen.findAllByRole('row');
    expect(rows.map((row) => row.textContent)).toEqual([
      'BranchIn serviceUnder repairRetired',
      'AKL01 Auckland310',
      'SYD01 Sydney201',
      'All branches511',
    ]);
    expect(screen.getByRole('link', { name: 'AKL01 Auckland' })).toHaveAttribute(
      'href',
      `/assets?productId=${miniExcavator.id}&branchId=${auckland.id}`,
    );
  });

  it('saves with the version that was loaded', async () => {
    serveMini();
    let ifMatch: string | null = null;
    let sent: unknown;
    server.use(
      signedInAs(admin),
      http.put(`/api/products/${miniExcavator.id}`, async ({ request }) => {
        ifMatch = request.headers.get('If-Match');
        sent = await request.json();
        return HttpResponse.json({
          ...miniExcavator,
          name: 'Mini digger',
          version: 'AAAAAAAAC9I=',
        });
      }),
    );
    const { user } = renderApp(`/catalogue/products/${miniExcavator.id}`);
    const name = await screen.findByLabelText('Name');

    await user.clear(name);
    await user.type(name, 'Mini digger');
    await user.click(screen.getByRole('button', { name: 'Remove specification 1' }));
    await user.click(screen.getByRole('switch', { name: 'Active' }));
    await user.click(screen.getByRole('button', { name: 'Save' }));

    expect(await screen.findByText('Product EXC-17 saved.')).toBeInTheDocument();
    expect(ifMatch).toBe(`"${miniExcavator.version}"`);
    expect(sent).toEqual({
      sku: 'EXC-17',
      name: 'Mini digger',
      description: miniExcavator.description,
      categoryId: 21,
      turnaroundMinutes: 90,
      serviceIntervalDays: null,
      serviceMinutes: 1440,
      specs: [],
      isActive: false,
      slug: miniExcavator.slug,
    });
    expect(screen.getByRole('heading', { name: 'EXC-17 Mini digger' })).toBeInTheDocument();
  });

  it('reloads the product when someone else saved it first', async () => {
    const current = serveMini();
    server.use(
      signedInAs(admin),
      http.put(`/api/products/${miniExcavator.id}`, () => {
        current.product = { ...miniExcavator, turnaroundMinutes: 30, version: 'AAAAAAAAC9M=' };
        return problem(412, 'STALE_VERSION', 'The record has changed since you loaded it.');
      }),
    );
    const { user } = renderApp(`/catalogue/products/${miniExcavator.id}`);

    await user.type(await screen.findByLabelText('Name'), ' 2');
    await user.click(screen.getByRole('button', { name: 'Save' }));

    expect(await screen.findByText('Someone else changed this product.')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByLabelText('Turnaround (minutes)')).toHaveValue('30'));
    expect(screen.getByLabelText('Name')).toHaveValue('Mini excavator');
  });

  it('shows a specification the API refused on its row', async () => {
    serveMini();
    server.use(
      signedInAs(admin),
      http.put(`/api/products/${miniExcavator.id}`, () =>
        problem(400, 'VALIDATION_FAILED', 'One or more fields are invalid.', {
          'specs[0].value': ['Use at most 200 characters.'],
        }),
      ),
    );
    const { user } = renderApp(`/catalogue/products/${miniExcavator.id}`);

    await user.click(await screen.findByRole('button', { name: 'Save' }));

    const value = screen.getByLabelText('Specification 1 value');
    const item = value.closest('.ant-form-item');
    expect(item).not.toBeNull();
    expect(
      await within(item as HTMLElement).findByText('Use at most 200 characters.'),
    ).toBeInTheDocument();
  });

  it('shows Not found for a product that does not exist', async () => {
    server.use(
      signedInAs(aucklandStaff),
      http.get('/api/products/99', () => problem(404, 'NOT_FOUND', 'The product was not found.')),
    );
    renderApp('/catalogue/products/99');

    expect(await screen.findByText('Not found')).toBeInTheDocument();
  });
});
