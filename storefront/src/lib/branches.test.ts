// @vitest-environment node
import { afterEach, describe, expect, it, vi } from 'vitest';
import { getPublicBranch, listPublicBranches } from '@/api/endpoints';
import { getBranch, getBranches } from './branches';
import { ApiReadError } from './cache';

vi.mock('next/server', () => ({ connection: vi.fn(async () => undefined) }));
vi.mock('@/api/endpoints', () => ({ listPublicBranches: vi.fn(), getPublicBranch: vi.fn() }));

const auckland = {
  slug: 'auckland',
  name: 'Auckland',
  region: 'North',
  addressLine: '1 Made-up Road',
  city: 'Auckland',
  postcode: '1010',
  phone: '09 000 0000',
  openingHours: [],
  closures: [],
};

afterEach(() => vi.clearAllMocks());

describe('branch reads', () => {
  it('cache the list for an hour under the branches tag', async () => {
    vi.mocked(listPublicBranches).mockResolvedValue({
      data: [auckland],
      status: 200,
      headers: new Headers(),
    });

    expect(await getBranches()).toEqual([auckland]);
    expect(listPublicBranches).toHaveBeenCalledWith({
      cache: 'force-cache',
      next: { revalidate: 3600, tags: ['branches'] },
    });
  });

  it('cache one branch under the branches tag and its own', async () => {
    vi.mocked(getPublicBranch).mockResolvedValue({
      data: auckland,
      status: 200,
      headers: new Headers(),
    });

    expect(await getBranch('auckland')).toEqual(auckland);
    expect(getPublicBranch).toHaveBeenCalledWith('auckland', {
      cache: 'force-cache',
      next: { revalidate: 3600, tags: ['branches', 'branch:auckland'] },
    });
  });

  it('give null for a branch the API does not have', async () => {
    vi.mocked(getPublicBranch).mockResolvedValue({
      data: { status: 404, code: 'NOT_FOUND', title: 'The branch was not found.' },
      status: 404,
      headers: new Headers(),
    });

    expect(await getBranch('gone')).toBeNull();
  });

  it.each(['Auckland', 'auckland--central', 'a'.repeat(61), '..%2Forders'])(
    'do not ask the API for %s, which is not a slug',
    async (slug) => {
      expect(await getBranch(slug)).toBeNull();
      expect(getPublicBranch).not.toHaveBeenCalled();
    },
  );

  it('throw on any other answer, so the page shows an error rather than nothing', async () => {
    vi.mocked(listPublicBranches).mockResolvedValue({
      data: { status: 429, code: 'TOO_MANY_REQUESTS', title: 'Too many requests.' },
      status: 429,
      headers: new Headers(),
    });

    await expect(getBranches()).rejects.toThrow(ApiReadError);
  });
});
