import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { ProductImageResponse, ProductResponse } from '../../api/model';
import { admin, aucklandStaff, categoryTree, miniExcavator } from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { problem, server, signedInAs } from '../../test/server';

function image(id: number, altText: string, sortOrder: number): ProductImageResponse {
  const key = `${String(id).repeat(64).slice(0, 64)}.png`;
  return {
    id,
    url: `/api/public/images/${key}`,
    contentType: 'image/png',
    width: 480,
    height: 360,
    byteSize: 12_800,
    altText,
    sortOrder,
  };
}

const front = image(1, 'The mini excavator from the front.', 0);
const side = image(2, 'The mini excavator from the side.', 1);
const withPictures: ProductResponse = { ...miniExcavator, images: [front, side] };
const page = `/catalogue/products/${miniExcavator.id}?tab=images`;

/** GET /api/products/50 answers with whatever `current` holds at the time. */
function serveMini(product: ProductResponse = withPictures) {
  const current = { product, reads: 0 };
  server.use(
    http.get(`/api/products/${miniExcavator.id}`, () => {
      current.reads += 1;
      return HttpResponse.json(current.product);
    }),
    http.get('/api/categories', () => HttpResponse.json(categoryTree)),
  );
  return current;
}

function png(bytes = 64): File {
  return new File([new Uint8Array(bytes)], 'front.png', { type: 'image/png' });
}

function rowTexts(): string[] {
  return screen
    .getAllByRole('row')
    .slice(1)
    .map((row) => row.textContent ?? '');
}

describe('product pictures', () => {
  it('shows staff the pictures in order, the first as the main one, with nothing to change', async () => {
    serveMini();
    server.use(signedInAs(aucklandStaff));
    renderApp(page);

    const pictures = await screen.findAllByRole('img', { name: /The mini excavator/ });
    expect(pictures.map((picture) => picture.getAttribute('src'))).toEqual([front.url, side.url]);
    expect(rowTexts()).toEqual([
      'Main pictureThe mini excavator from the front.480 × 36013 KB',
      'The mini excavator from the side.480 × 36013 KB',
    ]);
    expect(screen.getByRole('tab', { name: 'Pictures (2)' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Add picture' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Delete picture 1' })).not.toBeInTheDocument();
  });

  it('uploads the file itself with its own type and the description', async () => {
    const current = serveMini({ ...miniExcavator, images: [] });
    let sent: { type: string | null; alt: string | null; bytes: number } | null = null;
    server.use(
      signedInAs(admin),
      http.post(`/api/products/${miniExcavator.id}/images`, async ({ request }) => {
        sent = {
          type: request.headers.get('Content-Type'),
          alt: new URL(request.url).searchParams.get('alt'),
          bytes: (await request.arrayBuffer()).byteLength,
        };
        const added = { ...front, contentType: 'image/jpeg' };
        current.product = { ...miniExcavator, images: [added] };
        return HttpResponse.json(added, { status: 201 });
      }),
    );
    const { user } = renderApp(page);
    expect(await screen.findByText('No pictures yet.')).toBeInTheDocument();

    const jpeg = new File([new Uint8Array(300)], 'front.jpg', { type: 'image/jpeg' });
    await user.upload(screen.getByLabelText('Picture'), jpeg);
    await user.type(screen.getByLabelText('Description'), '  The mini excavator from the front. ');
    await user.click(screen.getByRole('button', { name: 'Add picture' }));

    expect(await screen.findByText('Picture added.')).toBeInTheDocument();
    expect(sent).toEqual({
      type: 'image/jpeg',
      alt: 'The mini excavator from the front.',
      bytes: 300,
    });
    expect(await screen.findByRole('img', { name: front.altText })).toBeInTheDocument();
    expect(screen.getByLabelText('Description')).toHaveValue('');
  });

  it('asks for a picture and a description before sending anything', async () => {
    serveMini({ ...miniExcavator, images: [] });
    let posts = 0;
    server.use(
      signedInAs(admin),
      http.post(`/api/products/${miniExcavator.id}/images`, () => {
        posts += 1;
        return HttpResponse.json(front, { status: 201 });
      }),
    );
    const { user } = renderApp(page);

    await user.click(await screen.findByRole('button', { name: 'Add picture' }));

    expect(await screen.findByText('Choose a picture.')).toBeInTheDocument();
    expect(
      screen.getByText('Say what the picture shows, for people who cannot see it.'),
    ).toBeInTheDocument();
    expect(posts).toBe(0);
  });

  it.each([
    [
      'a GIF',
      new File([new Uint8Array(64)], 'front.gif', { type: 'image/gif' }),
      'Send a PNG, JPEG or WebP image.',
    ],
    ['a file over 2 MB', png(2 * 1024 * 1024 + 1), 'Use a picture of at most 2 MB.'],
  ])('turns down %s before sending it', async (_, file, message) => {
    serveMini({ ...miniExcavator, images: [] });
    server.use(signedInAs(admin));
    renderApp(page);
    // A file chooser offers only the accepted types, but a file can still be dropped or forced in.
    const user = userEvent.setup({ applyAccept: false });

    await user.upload(await screen.findByLabelText('Picture'), file);
    await user.type(screen.getByLabelText('Description'), 'The front.');
    await user.click(screen.getByRole('button', { name: 'Add picture' }));

    expect(await screen.findByText(message)).toBeInTheDocument();
  });

  it('shows what the API said about the file on the picture field', async () => {
    serveMini({ ...miniExcavator, images: [] });
    server.use(
      signedInAs(admin),
      http.post(`/api/products/${miniExcavator.id}/images`, () =>
        problem(400, 'VALIDATION_FAILED', 'One or more fields are invalid.', {
          image: ['The file is not a PNG image.'],
        }),
      ),
    );
    const { user } = renderApp(page);

    await user.upload(await screen.findByLabelText('Picture'), png());
    await user.type(screen.getByLabelText('Description'), 'The front.');
    await user.click(screen.getByRole('button', { name: 'Add picture' }));

    const item = screen.getByLabelText('Picture').closest('.ant-form-item');
    expect(item).not.toBeNull();
    expect(
      await within(item as HTMLElement).findByText('The file is not a PNG image.'),
    ).toBeInTheDocument();
  });

  it('moves a picture by sending the whole new order', async () => {
    const current = serveMini();
    let order: unknown;
    server.use(
      signedInAs(admin),
      http.put(`/api/products/${miniExcavator.id}/images/order`, async ({ request }) => {
        order = await request.json();
        const moved = [
          { ...side, sortOrder: 0 },
          { ...front, sortOrder: 1 },
        ];
        current.product = { ...miniExcavator, images: moved };
        return HttpResponse.json(moved);
      }),
    );
    const { user } = renderApp(page);

    expect(await screen.findByRole('button', { name: 'Move picture 1 up' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Move picture 2 down' })).toBeDisabled();
    await user.click(screen.getByRole('button', { name: 'Move picture 1 down' }));

    await waitFor(() =>
      expect(rowTexts()[0]).toMatch(/^Main pictureThe mini excavator from the side\./),
    );
    expect(order).toEqual({ imageIds: [side.id, front.id] });
  });

  it('changes a description in a dialog', async () => {
    const current = serveMini();
    let sent: unknown;
    server.use(
      signedInAs(admin),
      http.put(`/api/products/${miniExcavator.id}/images/${side.id}`, async ({ request }) => {
        sent = await request.json();
        const changed = { ...side, altText: 'The left side, arm folded.' };
        current.product = { ...miniExcavator, images: [front, changed] };
        return HttpResponse.json(changed);
      }),
    );
    const { user } = renderApp(page);

    await user.click(
      await screen.findByRole('button', { name: 'Change the description of picture 2' }),
    );
    const dialog = await screen.findByRole('dialog', { name: 'Describe the picture' });
    const text = within(dialog).getByLabelText('Description');
    expect(text).toHaveValue(side.altText);
    await user.clear(text);
    await user.type(text, 'The left side, arm folded.');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));

    expect(await screen.findByText('The left side, arm folded.')).toBeInTheDocument();
    expect(sent).toEqual({ altText: 'The left side, arm folded.' });
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
  });

  it('deletes a picture only once asked', async () => {
    const current = serveMini();
    let deleted: string | null = null;
    server.use(
      signedInAs(admin),
      http.delete(`/api/products/${miniExcavator.id}/images/:imageId`, ({ params }) => {
        deleted = String(params.imageId);
        current.product = { ...miniExcavator, images: [{ ...side, sortOrder: 0 }] };
        return new HttpResponse(null, { status: 204 });
      }),
    );
    const { user } = renderApp(page);

    await user.click(await screen.findByRole('button', { name: 'Delete picture 1' }));
    expect(await screen.findByText('Delete picture 1?')).toBeInTheDocument();
    expect(deleted).toBeNull();
    await user.click(screen.getByRole('button', { name: 'Delete' }));

    await waitFor(() =>
      expect(screen.getAllByRole('img', { name: /The mini excavator/ })).toHaveLength(1),
    );
    expect(deleted).toBe(String(front.id));
  });

  it('offers no upload once a product has eight pictures', async () => {
    const eight = Array.from({ length: 8 }, (_, index) =>
      image(index + 1, `View ${index + 1}.`, index),
    );
    serveMini({ ...miniExcavator, images: eight });
    server.use(signedInAs(admin));
    renderApp(page);

    expect(
      await screen.findByText('A product has at most 8 pictures. Delete one to add another.'),
    ).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Add picture' })).not.toBeInTheDocument();
  });
});
