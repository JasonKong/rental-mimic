// @vitest-environment node
import { afterEach, describe, expect, it, vi } from 'vitest';
import { getPublicProduct, listPublicCategories, listPublicProducts } from '@/api/endpoints';
import type { PublicCategory } from '@/api/model';
import { findCategory, getProduct, getProducts, pageFrom, productHref } from './catalogue';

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

  it('read a search fresh each time', async () => {
    vi.mocked(listPublicProducts).mockResolvedValue(ok(empty));

    await getProducts('excavators', 1, '  mini ');

    expect(listPublicProducts).toHaveBeenCalledWith(
      { category: 'excavators', q: 'mini', page: 1, pageSize: 24 },
      { cache: 'no-store' },
    );
  });

  it('cache a product under its own tag too, and give null for one the API does not have', async () => {
    vi.mocked(getPublicProduct).mockResolvedValue({
      data: { status: 404, code: 'NOT_FOUND', title: 'The product was not found.' },
      status: 404,
      headers: new Headers(),
    });

    expect(await getProduct('mini-excavator')).toBeNull();
    expect(getPublicProduct).toHaveBeenCalledWith('mini-excavator', {
      cache: 'force-cache',
      next: { revalidate: 3600, tags: ['products', 'product:mini-excavator', 'categories'] },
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
