// @vitest-environment node
import { afterEach, describe, expect, it, vi } from 'vitest';
import { getPublicProduct, listPublicCategories, listPublicProducts } from '@/api/endpoints';
import type { PublicCategory } from '@/api/model';
import {
  findCategory,
  getAllProducts,
  getProduct,
  getProducts,
  maxSearchLength,
  pageFrom,
  productHref,
  searchFrom,
} from './catalogue';

vi.mock('next/server', () => ({ connection: vi.fn(async () => undefined) }));
vi.mock('@/api/endpoints', () => ({
  listPublicCategories: vi.fn(),
  listPublicProducts: vi.fn(),
  getPublicProduct: vi.fn(),
}));

const tree: PublicCategory[] = [
  {
    slug: 'earthmoving',
    name: 'Earthmoving',
    productCount: 3,
    children: [
      { slug: 'excavators', name: 'Excavators', productCount: 2 },
      { slug: 'loaders', name: 'Loaders', productCount: 1 },
    ],
  },
];
const empty = { items: [], page: 1, pageSize: 24, total: 0 };
const ok = <T>(data: T) => ({ data, status: 200 as const, headers: new Headers() });

afterEach(() => vi.clearAllMocks());

describe('catalogue reads', () => {
  it('find a top-level category with its subcategories, and a subcategory with its parent', async () => {
    vi.mocked(listPublicCategories).mockResolvedValue(ok(tree));

    expect(await findCategory('earthmoving')).toEqual({
      category: tree[0],
      parent: null,
      children: tree[0]?.children,
    });
    expect(await findCategory('loaders')).toEqual({
      category: { slug: 'loaders', name: 'Loaders', productCount: 1 },
      parent: tree[0],
      children: [],
    });
    expect(await findCategory('lifting')).toBeNull();
    expect(listPublicCategories).toHaveBeenCalledWith({
      cache: 'force-cache',
      next: { revalidate: 3600, tags: ['categories'] },
    });
  });

  it('cache a page of products under the products and categories tags', async () => {
    vi.mocked(listPublicProducts).mockResolvedValue(ok(empty));

    await getProducts('excavators', 2);

    expect(listPublicProducts).toHaveBeenCalledWith(
      { category: 'excavators', q: undefined, page: 2, pageSize: 24 },
      { cache: 'force-cache', next: { revalidate: 3600, tags: ['products', 'categories'] } },
    );
  });

  it('read every product a hundred at a time for the sitemap', async () => {
    const summary = (n: number) => ({
      slug: `product-${n}`,
      name: `Product ${n}`,
      description: '',
      category: { slug: 'excavators', name: 'Excavators' },
      image: null,
    });
    vi.mocked(listPublicProducts).mockImplementation(async ({ page = 1 } = {}) =>
      ok({
        items: Array.from({ length: page < 3 ? 100 : 5 }, (_, i) => summary((page - 1) * 100 + i)),
        page,
        pageSize: 100,
        total: 205,
      }),
    );

    const all = await getAllProducts();

    expect(all).toHaveLength(205);
    expect(all.at(-1)?.slug).toBe('product-204');
    expect(vi.mocked(listPublicProducts).mock.calls.map(([params]) => params)).toEqual([
      { page: 1, pageSize: 100 },
      { page: 2, pageSize: 100 },
      { page: 3, pageSize: 100 },
    ]);
    expect(listPublicProducts).toHaveBeenCalledWith(expect.anything(), {
      cache: 'force-cache',
      next: { revalidate: 3600, tags: ['products', 'categories'] },
    });
  });

  it('read a search fresh each time', async () => {
    vi.mocked(listPublicProducts).mockResolvedValue(ok(empty));

    await getProducts('excavators', 1, '  mini ');

    expect(listPublicProducts).toHaveBeenCalledWith(
      { category: 'excavators', q: 'mini', page: 1, pageSize: 24 },
      { cache: 'no-store' },
    );
  });

  it('cache a product under the products and categories tags, and give null for one the API does not have', async () => {
    vi.mocked(getPublicProduct).mockResolvedValue({
      data: { status: 404, code: 'NOT_FOUND', title: 'The product was not found.' },
      status: 404,
      headers: new Headers(),
    });

    expect(await getProduct('mini-excavator')).toBeNull();
    expect(getPublicProduct).toHaveBeenCalledWith('mini-excavator', {
      cache: 'force-cache',
      next: { revalidate: 3600, tags: ['products', 'categories'] },
    });
    expect(await getProduct('../orders')).toBeNull();
    expect(getPublicProduct).toHaveBeenCalledTimes(1);
  });
});

describe('page numbers', () => {
  it.each([
    [undefined, 1],
    ['3', 3],
    [['4', '5'], 4],
    ['0', 1],
    ['-2', 1],
    ['2.5', 1],
    ['abc', 1],
    ['999999', 1],
  ])('read %j as page %i', (value, page) => {
    expect(pageFrom(value)).toBe(page);
  });
});

it('puts a product under its own subcategory', () => {
  expect(productHref({ slug: 'mini-excavator', category: { slug: 'excavators' } })).toBe(
    '/equipment/excavators/mini-excavator',
  );
});

describe('searchFrom', () => {
  it('trims, cuts to the most the API takes, and is undefined when there is nothing', () => {
    expect(searchFrom('  mini  ')).toBe('mini');
    expect(searchFrom(['saw', 'other'])).toBe('saw');
    expect(searchFrom('x'.repeat(200))).toHaveLength(maxSearchLength);
    expect(searchFrom(`drill${' '.repeat(100)}zzz`)).toBe('drill');
    expect(searchFrom('   ')).toBeUndefined();
    expect(searchFrom(undefined)).toBeUndefined();
  });
});
