// @vitest-environment node
import { http, HttpResponse } from 'msw';
import { setupServer } from 'msw/node';
import { afterAll, afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { getPublicProduct, listPublicCategories } from '../api/endpoints';

const server = setupServer();

beforeAll(() => server.listen({ onUnhandledFrame: 'error' }));
afterEach(() => {
  server.resetHandlers();
  vi.unstubAllEnvs();
});
afterAll(() => server.close());

describe('apiFetch on the server', () => {
  it('calls the API directly with the storefront token', async () => {
    vi.stubEnv('API_URL', 'http://api.test:8080');
    vi.stubEnv('API_TOKEN', 'made-up-token');
    let token: string | null = null;
    server.use(
      http.get('http://api.test:8080/api/public/categories', ({ request }) => {
        token = request.headers.get('x-storefront-token');
        return HttpResponse.json([
          { slug: 'earthmoving', name: 'Earthmoving', productCount: 1, children: [] },
        ]);
      }),
    );

    const response = await listPublicCategories();

    expect(response.status).toBe(200);
    expect(response.data).toEqual([
      { slug: 'earthmoving', name: 'Earthmoving', productCount: 1, children: [] },
    ]);
    expect(token).toBe('made-up-token');
  });

  it('returns a 404 as a status rather than throwing', async () => {
    vi.stubEnv('API_URL', 'http://api.test:8080');
    server.use(
      http.get('http://api.test:8080/api/public/products/gone', () =>
        HttpResponse.json({ status: 404, code: 'NOT_FOUND', title: 'Not found' }, { status: 404 }),
      ),
    );

    const response = await getPublicProduct('gone');

    expect(response.status).toBe(404);
  });

  it('refuses a slug that would reach past the public API', async () => {
    vi.stubEnv('API_URL', 'http://api.test:8080');

    await expect(getPublicProduct('../../orders')).rejects.toThrow('Only the public API');
  });
});
