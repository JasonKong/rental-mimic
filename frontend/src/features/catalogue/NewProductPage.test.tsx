import { screen, waitFor } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { admin, categoryTree, miniExcavator, northManager } from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { problem, server, signedInAs } from '../../test/server';

describe('new product', () => {
  it('is for admins only', async () => {
    server.use(signedInAs(northManager));
    renderApp('/catalogue/products/new');

    expect(await screen.findByText('Not allowed')).toBeInTheDocument();
  });

  it('creates a product with its specifications and opens it', async () => {
    let sent: unknown;
    server.use(
      signedInAs(admin),
      http.get('/api/categories', () => HttpResponse.json(categoryTree)),
      http.post('/api/products', async ({ request }) => {
        sent = await request.json();
        return HttpResponse.json(miniExcavator, { status: 201 });
      }),
      http.get(`/api/products/${miniExcavator.id}`, () => HttpResponse.json(miniExcavator)),
    );
    const { router, user } = renderApp('/catalogue/products/new');

    await user.type(await screen.findByLabelText('SKU'), 'exc-17');
    await user.type(screen.getByLabelText('Name'), 'Mini excavator');
    await user.click(screen.getByRole('combobox', { name: 'Category' }));
    await user.click(await screen.findByTitle('Excavators'));
    await user.type(screen.getByLabelText('Service every (days)'), '180');
    await user.click(screen.getByRole('button', { name: /Add a specification/ }));
    await user.type(screen.getByLabelText('Specification 1 name'), 'Operating weight');
    await user.type(screen.getByLabelText('Specification 1 value'), '1.7 t');
    await user.click(screen.getByRole('button', { name: 'Create product' }));

    await waitFor(() =>
      expect(router.state.location.pathname).toBe(`/catalogue/products/${miniExcavator.id}`),
    );
    expect(sent).toEqual({
      sku: 'EXC-17',
      name: 'Mini excavator',
      description: '',
      categoryId: 21,
      turnaroundMinutes: 60,
      serviceIntervalDays: 180,
      serviceMinutes: 1440,
      specs: [{ name: 'Operating weight', value: '1.7 t' }],
      slug: null,
    });
    expect(await screen.findByText('Product EXC-17 created.')).toBeInTheDocument();
  });

  it('checks the fields before asking the API', async () => {
    server.use(
      signedInAs(admin),
      http.get('/api/categories', () => HttpResponse.json(categoryTree)),
    );
    const { user } = renderApp('/catalogue/products/new');

    await user.type(await screen.findByLabelText('SKU'), 'exc--1');
    await user.click(screen.getByRole('button', { name: /Add a specification/ }));
    await user.click(screen.getByRole('button', { name: 'Create product' }));

    expect(
      await screen.findByText(
        'Use capital letters and digits, with single hyphens between them, such as EXC-17.',
      ),
    ).toBeInTheDocument();
    // antd shows each field's error when its own check finishes, so wait for them all.
    await waitFor(() => expect(screen.getAllByText('Enter a name.')).toHaveLength(2));
    expect(await screen.findByText('Choose a subcategory.')).toBeInTheDocument();
    expect(await screen.findByText('Enter a value.')).toBeInTheDocument();
  });

  it('puts the API field errors on their fields, specifications included', async () => {
    server.use(
      signedInAs(admin),
      http.get('/api/categories', () => HttpResponse.json(categoryTree)),
      http.post('/api/products', () =>
        problem(400, 'VALIDATION_FAILED', 'One or more fields are invalid.', {
          sku: ['SKU EXC-17 is already used.'],
          'specs[1].name': ['This name is already listed.'],
        }),
      ),
    );
    const { user } = renderApp('/catalogue/products/new');

    await user.type(await screen.findByLabelText('SKU'), 'EXC-17');
    await user.type(screen.getByLabelText('Name'), 'Mini excavator');
    await user.click(screen.getByRole('combobox', { name: 'Category' }));
    await user.click(await screen.findByTitle('Excavators'));
    for (const row of [1, 2]) {
      await user.click(screen.getByRole('button', { name: /Add a specification/ }));
      await user.type(screen.getByLabelText(`Specification ${row} name`), 'Weight');
      await user.type(screen.getByLabelText(`Specification ${row} value`), `${row} t`);
    }
    await user.click(screen.getByRole('button', { name: 'Create product' }));

    expect(await screen.findByText('SKU EXC-17 is already used.')).toBeInTheDocument();
    expect(screen.getByText('This name is already listed.')).toBeInTheDocument();
  });
});
