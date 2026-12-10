// @vitest-environment node
import { afterEach, describe, expect, it, vi } from 'vitest';
import { getBranches } from '@/lib/branches';
import { getAllProducts, getCategories } from '@/lib/catalogue';
import robots from './robots';
import sitemap from './sitemap';

vi.mock('@/lib/site', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@/lib/site')>()),
  siteUrl: vi.fn(async () => new URL('https://hire.example.nz')),
}));
vi.mock('@/lib/branches', () => ({ getBranches: vi.fn() }));
vi.mock('@/lib/catalogue', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@/lib/catalogue')>()),
  getCategories: vi.fn(),
  getAllProducts: vi.fn(),
}));

afterEach(() => {
  vi.clearAllMocks();
  vi.unstubAllEnvs();
});

describe('the sitemap', () => {
  it('lists the pages, the categories, every active product and the branches', async () => {
    vi.mocked(getCategories).mockResolvedValue([
      {
        slug: 'earthmoving',
        name: 'Earthmoving',
        productCount: 1,
        children: [{ slug: 'excavators', name: 'Excavators', productCount: 1 }],
      },
    ]);
    vi.mocked(getAllProducts).mockResolvedValue([
      {
        slug: 'mini-excavator',
        name: 'Mini excavator',
        description: '',
        category: { slug: 'excavators', name: 'Excavators' },
        image: null,
      },
    ]);
    vi.mocked(getBranches).mockResolvedValue([
      {
        slug: 'auckland',
        name: 'Auckland',
        region: 'North',
        addressLine: '1 Made-up Road',
        city: 'Auckland',
        postcode: '1010',
        phone: '09 000 0000',
      },
    ]);

    expect((await sitemap()).map((entry) => entry.url)).toEqual([
      'https://hire.example.nz/',
      'https://hire.example.nz/equipment',
      'https://hire.example.nz/equipment/earthmoving',
      'https://hire.example.nz/equipment/excavators',
      'https://hire.example.nz/equipment/excavators/mini-excavator',
      'https://hire.example.nz/branches',
      'https://hire.example.nz/branches/auckland',
      'https://hire.example.nz/how-hiring-works',
      'https://hire.example.nz/deposits',
      'https://hire.example.nz/privacy',
      'https://hire.example.nz/terms',
    ]);
  });
});

describe('robots.txt', () => {
  it('allows the pages and pictures, keeps crawlers off the API and the hook, and names the sitemap', async () => {
    expect(await robots()).toEqual({
      rules: {
        userAgent: '*',
        allow: ['/', '/api/public/images/'],
        disallow: ['/api/', '/hooks/'],
      },
      sitemap: 'https://hire.example.nz/sitemap.xml',
    });
  });

  it('disallows everything and names no sitemap when NO_INDEX is true', async () => {
    vi.stubEnv('NO_INDEX', 'true');

    expect(await robots()).toEqual({ rules: { userAgent: '*', disallow: '/' } });
  });
});
