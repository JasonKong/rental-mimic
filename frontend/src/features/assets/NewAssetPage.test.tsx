import { screen, waitFor } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import {
  admin,
  auckland,
  aucklandExcavator,
  hamilton,
  miniExcavator,
  northManager,
  productSummaryOf,
  summaryOf,
} from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { problem, server, signedInAs } from '../../test/server';

function serveChoices() {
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
  );
}

describe('new asset', () => {
  it('is for admins only', async () => {
    server.use(signedInAs(northManager));
    renderApp('/assets/new');

    expect(await screen.findByText('Not allowed')).toBeInTheDocument();
  });

  it('adds an asset and opens it', async () => {
    serveChoices();
    let sent: unknown;
    server.use(
      signedInAs(admin),
      http.post('/api/assets', async ({ request }) => {
        sent = await request.json();
        return HttpResponse.json(aucklandExcavator, { status: 201 });
      }),
      http.get(`/api/assets/${aucklandExcavator.id}`, () => HttpResponse.json(aucklandExcavator)),
      http.get(`/api/assets/${aucklandExcavator.id}/status-changes`, () => HttpResponse.json([])),
    );
    const { router, user } = renderApp('/assets/new');

    await user.type(await screen.findByLabelText('Asset tag'), 'exc-0001');
    await user.click(screen.getByRole('combobox', { name: 'Product' }));
    await user.click(await screen.findByTitle('EXC-17 Mini excavator'));
    await user.click(screen.getByRole('combobox', { name: 'Branch' }));
    await user.click(await screen.findByTitle('AKL01 Auckland'));
    await user.type(screen.getByLabelText('Serial number'), 'ME17-2026-001');
    await user.type(screen.getByLabelText('Acquired on'), '2026-06-01');
    await user.click(screen.getByRole('button', { name: 'Add asset' }));

    await waitFor(() =>
      expect(router.state.location.pathname).toBe(`/assets/${aucklandExcavator.id}`),
    );
    expect(sent).toEqual({
      assetTag: 'EXC-0001',
      productId: miniExcavator.id,
      branchId: auckland.id,
      serialNumber: 'ME17-2026-001',
      acquiredOn: '2026-06-01',
    });
    expect(await screen.findByText('Asset EXC-0001 added.')).toBeInTheDocument();
  });

  it('checks the fields first and puts the API field errors on them', async () => {
    serveChoices();
    server.use(
      signedInAs(admin),
      http.post('/api/assets', () =>
        problem(400, 'VALIDATION_FAILED', 'One or more fields are invalid.', {
          assetTag: ['Asset tag EXC-0001 is already used.'],
        }),
      ),
    );
    const { user } = renderApp('/assets/new');

    await user.click(await screen.findByRole('button', { name: 'Add asset' }));
    expect(
      await screen.findByText(
        'Use three capital letters, a hyphen and four digits, such as EXC-0042.',
      ),
    ).toBeInTheDocument();
    expect(screen.getByText('Choose a product.')).toBeInTheDocument();
    expect(screen.getByText('Choose a branch.')).toBeInTheDocument();

    await user.type(screen.getByLabelText('Asset tag'), 'EXC-0001');
    await user.click(screen.getByRole('combobox', { name: 'Product' }));
    await user.click(await screen.findByTitle('EXC-17 Mini excavator'));
    await user.click(screen.getByRole('combobox', { name: 'Branch' }));
    await user.click(await screen.findByTitle('AKL01 Auckland'));
    await user.type(screen.getByLabelText('Serial number'), 'X');
    await user.type(screen.getByLabelText('Acquired on'), '2026-06-01');
    await user.click(screen.getByRole('button', { name: 'Add asset' }));

    expect(await screen.findByText('Asset tag EXC-0001 is already used.')).toBeInTheDocument();
  });
});
