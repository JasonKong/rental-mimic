// @vitest-environment node
import { revalidateTag } from 'next/cache';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { POST } from './route';

vi.mock('next/cache', () => ({ revalidateTag: vi.fn() }));

const secret = 'a-made-up-revalidate-secret-of-40-chars!';

function hook(body: unknown, authorization: string | null = `Bearer ${secret}`) {
  const headers = new Headers({ 'Content-Type': 'application/json' });
  if (authorization !== null) {
    headers.set('Authorization', authorization);
  }

  return POST(
    new Request('http://localhost:5190/hooks/revalidate', {
      method: 'POST',
      headers,
      body: typeof body === 'string' ? body : JSON.stringify(body),
    }),
  );
}

beforeEach(() => vi.stubEnv('REVALIDATE_SECRET', secret));
afterEach(() => {
  vi.unstubAllEnvs();
  vi.clearAllMocks();
});

describe('the revalidate hook', () => {
  it('drops each tag it is sent at once, without serving the old read meanwhile', async () => {
    const response = await hook({ tags: ['products', 'categories', 'products'] });

    expect(response.status).toBe(200);
    expect(await response.json()).toEqual({ revalidated: ['products', 'categories'] });
    expect(vi.mocked(revalidateTag).mock.calls).toEqual([
      ['products', { expire: 0 }],
      ['categories', { expire: 0 }],
    ]);
  });

  it.each([
    ['no secret', null],
    ['a wrong secret', 'Bearer not-the-secret'],
    ['the secret without Bearer', secret],
  ])('turns away a request with %s', async (_, authorization) => {
    const response = await hook({ tags: ['products'] }, authorization);

    expect(response.status).toBe(401);
    expect(await response.json()).toMatchObject({ code: 'UNAUTHENTICATED' });
    expect(revalidateTag).not.toHaveBeenCalled();
  });

  it('takes nothing when the storefront has no secret set', async () => {
    vi.stubEnv('REVALIDATE_SECRET', '');

    const response = await hook({ tags: ['products'] }, 'Bearer ');

    expect(response.status).toBe(401);
    expect(revalidateTag).not.toHaveBeenCalled();
  });

  it.each([
    ['a body that is not JSON', 'tags=products'],
    ['no tags', {}],
    ['an empty list', { tags: [] }],
    ['a tag it does not know', { tags: ['products', 'orders'] }],
    ['a tag that is not text', { tags: [42] }],
  ])('refuses %s', async (_, body) => {
    const response = await hook(body);

    expect(response.status).toBe(400);
    expect(await response.json()).toMatchObject({ code: 'VALIDATION_FAILED' });
    expect(revalidateTag).not.toHaveBeenCalled();
  });
});
