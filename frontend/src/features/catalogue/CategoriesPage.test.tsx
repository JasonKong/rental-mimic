import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { CategoryTreeNode } from '../../api/model';
import { admin, aucklandStaff, categoryTree } from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { problem, server, signedInAs } from '../../test/server';

/** GET /api/categories answers with whatever `current` holds at the time. */
function serveTree(current: { tree: CategoryTreeNode[] } = { tree: categoryTree }) {
  server.use(http.get('/api/categories', () => HttpResponse.json(current.tree)));
  return current;
}

describe('category management', () => {
  it('is for admins only', async () => {
    server.use(signedInAs(aucklandStaff));
    serveTree();
    renderApp('/catalogue/categories');

    expect(await screen.findByText('Not allowed')).toBeInTheDocument();
  });

  it('moves a category up among its siblings', async () => {
    const current = serveTree();
    let sent: unknown;
    server.use(
      signedInAs(admin),
      http.put('/api/categories/22', async ({ request }) => {
        sent = await request.json();
        const [earthmoving, lifting] = categoryTree;
        current.tree = [
          { ...earthmoving!, children: [...earthmoving!.children].reverse() },
          lifting!,
        ];
        return HttpResponse.json({
          id: 22,
          parentId: 20,
          name: 'Loaders',
          sortOrder: 0,
          productCount: 1,
        });
      }),
    );
    const { user } = renderApp('/catalogue/categories');
    await screen.findByText('Loaders');

    expect(screen.getByRole('button', { name: 'Move Excavators up' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Move Loaders down' })).toBeDisabled();
    await user.click(screen.getByRole('button', { name: 'Move Loaders up' }));

    expect(sent).toEqual({ name: 'Loaders', sortOrder: 0 });
    await waitFor(() =>
      expect(screen.getByRole('button', { name: 'Move Loaders up' })).toBeDisabled(),
    );
  });

  it('adds a subcategory and shows the API refusing a duplicate name on the field', async () => {
    serveTree();
    let sent: unknown;
    server.use(
      signedInAs(admin),
      http.post('/api/categories', async ({ request }) => {
        sent = await request.json();
        return problem(400, 'VALIDATION_FAILED', 'One or more fields are invalid.', {
          name: ['There is already a category called Booms here.'],
        });
      }),
    );
    const { user } = renderApp('/catalogue/categories');
    await user.click(await screen.findByRole('button', { name: 'Add a subcategory to Lifting' }));
    const dialog = await screen.findByRole('dialog', { name: 'New subcategory of Lifting' });

    await user.type(within(dialog).getByLabelText('Name'), 'Booms');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));

    expect(
      await within(dialog).findByText('There is already a category called Booms here.'),
    ).toBeInTheDocument();
    expect(sent).toEqual({ name: 'Booms', parentId: 30, slug: null });
  });

  it('checks a slug before asking the API and shows the API refusing a taken one', async () => {
    serveTree();
    let sent: unknown;
    server.use(
      signedInAs(admin),
      http.post('/api/categories', async ({ request }) => {
        sent = await request.json();
        return problem(400, 'VALIDATION_FAILED', 'One or more fields are invalid.', {
          slug: ['Another category already uses lifting.'],
        });
      }),
    );
    const { user } = renderApp('/catalogue/categories');
    await user.click(await screen.findByRole('button', { name: /New category/ }));
    const dialog = await screen.findByRole('dialog', { name: 'New category' });
    const slug = within(dialog).getByLabelText('Slug');

    await user.type(within(dialog).getByLabelText('Name'), 'Lifting gear');
    await user.type(slug, 'Lifting Gear');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));

    expect(
      await within(dialog).findByText(
        'Use lower-case letters and digits with single hyphens between them, such as mini-excavators.',
      ),
    ).toBeInTheDocument();
    expect(sent).toBeUndefined();

    await user.clear(slug);
    await user.type(slug, 'lifting');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));

    expect(
      await within(dialog).findByText('Another category already uses lifting.'),
    ).toBeInTheDocument();
    expect(sent).toEqual({ name: 'Lifting gear', parentId: null, slug: 'lifting' });
  });

  it('checks the name before asking the API', async () => {
    serveTree();
    server.use(signedInAs(admin));
    const { user } = renderApp('/catalogue/categories');
    await user.click(await screen.findByRole('button', { name: /New category/ }));
    const dialog = await screen.findByRole('dialog', { name: 'New category' });

    await user.click(within(dialog).getByRole('button', { name: 'Save' }));

    expect(await within(dialog).findByText('Enter a name.')).toBeInTheDocument();
  });

  it('renames a category in place', async () => {
    serveTree();
    let sent: unknown;
    server.use(
      signedInAs(admin),
      http.put('/api/categories/30', async ({ request }) => {
        sent = await request.json();
        return HttpResponse.json({
          id: 30,
          parentId: null,
          name: 'Access',
          slug: 'access',
          sortOrder: 1,
          productCount: 0,
        });
      }),
    );
    const { user } = renderApp('/catalogue/categories');
    await user.click(await screen.findByRole('button', { name: 'Rename Lifting' }));
    const dialog = await screen.findByRole('dialog', { name: 'Rename Lifting' });
    const name = within(dialog).getByLabelText('Name');

    const slug = within(dialog).getByLabelText('Slug');
    expect(slug).toHaveValue('lifting');

    await user.clear(name);
    await user.type(name, 'Access');
    await user.clear(slug);
    await user.type(slug, 'access');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));

    expect(await screen.findByText('Category Access saved.')).toBeInTheDocument();
    expect(sent).toEqual({ name: 'Access', sortOrder: 1, slug: 'access' });
  });

  it('deletes only an empty category', async () => {
    serveTree();
    let deleted = false;
    server.use(
      signedInAs(admin),
      http.delete('/api/categories/31', () => {
        deleted = true;
        return new HttpResponse(null, { status: 204 });
      }),
    );
    const { user } = renderApp('/catalogue/categories');
    await screen.findByText('Scissor lifts');

    expect(screen.getByRole('button', { name: 'Delete Excavators' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Delete Lifting' })).toBeDisabled();
    await user.click(screen.getByRole('button', { name: 'Delete Scissor lifts' }));
    await user.click(await screen.findByRole('button', { name: 'Delete' }));

    expect(await screen.findByText('Category deleted.')).toBeInTheDocument();
    expect(deleted).toBe(true);
  });
});
