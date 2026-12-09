// @vitest-environment node
import { afterEach, describe, expect, it, vi } from 'vitest';
import { generateMetadata } from './layout';

vi.mock('@/lib/site', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@/lib/site')>()),
  siteUrl: vi.fn(async () => new URL('https://hire.example.nz')),
}));
vi.mock('@/components/SiteHeader', () => ({ SiteHeader: () => null }));
vi.mock('@/components/SiteFooter', () => ({ SiteFooter: () => null }));

afterEach(() => vi.unstubAllEnvs());

describe('the root layout metadata', () => {
  it('says nothing about indexing by default', async () => {
    expect((await generateMetadata()).robots).toBeUndefined();
  });

  it('says noindex for every page when NO_INDEX is true', async () => {
    vi.stubEnv('NO_INDEX', 'true');

    expect((await generateMetadata()).robots).toEqual({ index: false, follow: false });
  });
});
