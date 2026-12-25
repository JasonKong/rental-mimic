import { render, screen, within } from '@testing-library/react';
import { renderToString } from 'react-dom/server';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
  getPublicAvailability,
  getPublicBranch,
  getShopCart,
  searchPublicAvailableProducts,
} from '@/api/endpoints';
import type {
  PublicBranchSummary,
  PublicCategory,
  PublicProduct,
  PublicProductSummary,
} from '@/api/model';
import { getBranches } from '@/lib/branches';
import { findCategory, getCategories, getProduct, getProducts } from '@/lib/catalogue';
import HomePage from '../page';
import ProductPage, { generateMetadata as productMetadata } from './[category]/[product]/page';
import CategoryPage, { generateMetadata as categoryMetadata } from './[category]/page';
import EquipmentPage from './page';

vi.mock('next/navigation', async (importOriginal) => ({
  ...(await importOriginal<typeof import('next/navigation')>()),
  usePathname: () => '/equipment',
  useRouter: () => ({ push: vi.fn() }),
  useSearchParams: () => new URLSearchParams(),
}));
vi.mock('@/lib/branches', () => ({ getBranches: vi.fn() }));
vi.mock('@/api/endpoints', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@/api/endpoints')>()),
  getShopCart: vi.fn(async () => ({ status: 401, headers: new Headers(), data: {} })),
  getPublicBranch: vi.fn(async () => ({ status: 404, headers: new Headers(), data: {} })),
  getPublicAvailability: vi.fn(),
  listPublicProductAvailability: vi.fn(async () => ({ status: 200, data: [] })),
  searchPublicAvailableProducts: vi.fn(),
}));
vi.mock('next/server', () => ({ connection: vi.fn() }));
vi.mock('@/lib/site', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@/lib/site')>()),
  siteUrl: vi.fn(async () => new URL('https://hire.example.nz')),
}));
vi.mock('@/lib/catalogue', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@/lib/catalogue')>()),
  getCategories: vi.fn(),
  findCategory: vi.fn(),
  getProducts: vi.fn(),
  getProduct: vi.fn(),
}));

const earthmoving: PublicCategory = {
  slug: 'earthmoving',
  name: 'Earthmoving',
  productCount: 3,
  children: [
    { slug: 'excavators', name: 'Excavators', productCount: 2 },
    { slug: 'loaders', name: 'Loaders', productCount: 1 },
  ],
};
const excavators = { slug: 'excavators', name: 'Excavators' };
const front = {
  url: '/api/public/images/aaaa.png',
  width: 480,
  height: 360,
  altText: 'The mini excavator from the front.',
};
const miniSummary: PublicProductSummary = {
  slug: 'mini-excavator',
  name: 'Mini excavator',
  description: 'A small excavator for tight sites.',
  category: excavators,
  image: front,
};
const bigSummary: PublicProductSummary = {
  slug: 'big-excavator',
  name: 'Big excavator',
  description: '',
  category: excavators,
  image: null,
};
const mini: PublicProduct = {
  slug: 'mini-excavator',
  name: 'Mini excavator',
  description: 'A small excavator for tight sites.',
  category: excavators,
  topCategory: { slug: 'earthmoving', name: 'Earthmoving' },
  specs: [
    { name: 'Operating weight', value: '1.7 t' },
    { name: 'Dig depth', value: '2.2 m' },
  ],
  images: [front, { ...front, url: '/api/public/images/bbbb.png', altText: 'The side.' }],
};

const categoryPage = (category: string, query: Record<string, string> = {}) =>
  CategoryPage({ params: Promise.resolve({ category }), searchParams: Promise.resolve(query) });
const productPage = (category: string, product: string) =>
  ProductPage({ params: Promise.resolve({ category, product }) });

afterEach(() => vi.clearAllMocks());

describe('home page', () => {
  it('links the top-level categories with their counts and the branches', async () => {
    vi.mocked(getCategories).mockResolvedValue([earthmoving]);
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

    render(await HomePage());

    expect(screen.getAllByRole('heading', { level: 1 })).toHaveLength(1);
    expect(screen.getByRole('link', { name: 'Earthmoving 3 products' })).toHaveAttribute(
      'href',
      '/equipment/earthmoving',
    );
    expect(screen.getByRole('link', { name: 'Auckland' })).toHaveAttribute(
      'href',
      '/branches/auckland',
    );
  });
});

describe('equipment page', () => {
  it('lists the top-level categories with their subcategories', async () => {
    vi.mocked(getCategories).mockResolvedValue([earthmoving]);

    render(await EquipmentPage());

    expect(screen.getByRole('link', { name: 'Earthmoving' })).toHaveAttribute(
      'href',
      '/equipment/earthmoving',
    );
    expect(screen.getByRole('link', { name: 'Loaders' })).toHaveAttribute(
      'href',
      '/equipment/loaders',
    );
  });
});

describe('category page', () => {
  it('shows a top-level category with its subcategories and a page of products', async () => {
    vi.mocked(findCategory).mockResolvedValue({
      category: earthmoving,
      parent: null,
      children: earthmoving.children,
    });
    vi.mocked(getProducts).mockResolvedValue({
      items: [bigSummary, miniSummary],
      page: 1,
      pageSize: 2,
      total: 3,
    });

    render(await categoryPage('earthmoving'));

    expect(getProducts).toHaveBeenCalledWith('earthmoving', 1, undefined);
    expect(screen.getByRole('heading', { level: 1, name: 'Earthmoving' })).toBeInTheDocument();
    const kinds = screen.getByRole('navigation', { name: 'Kinds of earthmoving' });
    expect(within(kinds).getByRole('link', { name: 'Excavators (2)' })).toHaveAttribute(
      'href',
      '/equipment/excavators',
    );
    expect(screen.getByText('3 products')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Mini excavator' })).toHaveAttribute(
      'href',
      '/equipment/excavators/mini-excavator',
    );
    expect(screen.getByRole('img', { name: front.altText })).toBeInTheDocument();
    expect(screen.getByText('No picture yet')).toBeInTheDocument();
    const pages = screen.getByRole('navigation', { name: 'Pages' });
    expect(within(pages).getByText('Page 1 of 2')).toBeInTheDocument();
    expect(within(pages).getByRole('link', { name: 'Next page' })).toHaveAttribute(
      'href',
      '/equipment/earthmoving?page=2',
    );
  });

  it('searches with a plain form and keeps the search across pages', async () => {
    vi.mocked(findCategory).mockResolvedValue({
      category: earthmoving.children[0]!,
      parent: earthmoving,
      children: [],
    });
    vi.mocked(getProducts).mockResolvedValue({
      items: [miniSummary],
      page: 2,
      pageSize: 1,
      total: 3,
    });

    render(await categoryPage('excavators', { q: ' mini ', page: '2' }));

    expect(getProducts).toHaveBeenCalledWith('excavators', 2, 'mini');
    const form = screen.getByRole('search');
    expect(form).toHaveAttribute('method', 'get');
    expect(form).toHaveAttribute('action', '/equipment/excavators');
    expect(screen.getByRole('searchbox', { name: 'Search excavators' })).toHaveValue('mini');
    expect(screen.getByText('3 products match "mini".')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Previous page' })).toHaveAttribute(
      'href',
      '/equipment/excavators?q=mini',
    );
    expect(screen.getByRole('link', { name: 'Next page' })).toHaveAttribute(
      'href',
      '/equipment/excavators?q=mini&page=3',
    );
    const breadcrumb = screen.getByRole('navigation', { name: 'Breadcrumb' });
    expect(within(breadcrumb).getByRole('link', { name: 'Earthmoving' })).toHaveAttribute(
      'href',
      '/equipment/earthmoving',
    );
    expect(within(breadcrumb).getByText('Excavators')).toHaveAttribute('aria-current', 'page');
  });

  it('says when a search finds nothing', async () => {
    vi.mocked(findCategory).mockResolvedValue({
      category: earthmoving,
      parent: null,
      children: earthmoving.children,
    });
    vi.mocked(getProducts).mockResolvedValue({ items: [], page: 1, pageSize: 24, total: 0 });

    render(await categoryPage('earthmoving', { q: 'crane' }));

    expect(screen.getByText('No products match "crane".')).toBeInTheDocument();
    expect(screen.queryByRole('navigation', { name: 'Pages' })).not.toBeInTheDocument();
  });

  it('gives each page of a category its own canonical address, and keeps searches out of the index', async () => {
    vi.mocked(findCategory).mockResolvedValue({
      category: earthmoving,
      parent: null,
      children: earthmoving.children,
    });
    const metadata = (query: Record<string, string>) =>
      categoryMetadata({
        params: Promise.resolve({ category: 'earthmoving' }),
        searchParams: Promise.resolve(query),
      });

    const first = await metadata({});
    expect(first.alternates?.canonical).toBe('/equipment/earthmoving');
    expect(first.robots).toBeUndefined();
    expect((await metadata({ page: '2' })).alternates?.canonical).toBe(
      '/equipment/earthmoving?page=2',
    );
    const search = await metadata({ q: 'mini', page: '2' });
    expect(search.alternates?.canonical).toBe('/equipment/earthmoving');
    expect(search.robots).toEqual({ index: false, follow: true });
  });

  it('is not found for a category the tree does not have', async () => {
    vi.mocked(findCategory).mockResolvedValue(null);

    await expect(categoryPage('lifting')).rejects.toMatchObject({
      digest: expect.stringContaining('404'),
    });
    expect(getProducts).not.toHaveBeenCalled();
    expect(
      await categoryMetadata({
        params: Promise.resolve({ category: 'lifting' }),
        searchParams: Promise.resolve({}),
      }),
    ).toEqual({ title: 'Category not found' });
  });
});

describe('product page', () => {
  const auckland: PublicBranchSummary = {
    slug: 'auckland',
    name: 'Auckland',
    region: 'North',
    addressLine: '1 Made-up Road',
    city: 'Auckland',
    postcode: '1010',
    phone: '09 000 0000',
  };

  beforeEach(() => vi.mocked(getBranches).mockResolvedValue([auckland]));

  it('shows the pictures, the description and the specifications', async () => {
    vi.mocked(getProduct).mockResolvedValue(mini);

    render(await productPage('excavators', 'mini-excavator'));

    expect(screen.getByRole('heading', { level: 1, name: 'Mini excavator' })).toBeInTheDocument();
    expect(screen.getByText('A small excavator for tight sites.')).toBeInTheDocument();
    expect(
      screen
        .getAllByRole('img')
        .map((image) => [image.getAttribute('alt'), image.getAttribute('src')]),
    ).toEqual([
      [front.altText, front.url],
      ['The side.', '/api/public/images/bbbb.png'],
    ]);
    expect(screen.getByText('Operating weight').nextElementSibling).toHaveTextContent('1.7 t');
    const breadcrumb = screen.getByRole('navigation', { name: 'Breadcrumb' });
    expect(
      within(breadcrumb)
        .getAllByRole('link')
        .map((link) => link.getAttribute('href')),
    ).toEqual(['/', '/equipment', '/equipment/earthmoving', '/equipment/excavators']);
  });

  it('carries its structured data and its main picture for search engines and links', async () => {
    vi.mocked(getProduct).mockResolvedValue(mini);

    const { container } = render(await productPage('excavators', 'mini-excavator'));

    const script = container.querySelector('script[type="application/ld+json"]');
    expect(JSON.parse(script?.textContent ?? '')).toMatchObject({
      '@type': 'Product',
      name: 'Mini excavator',
      url: 'https://hire.example.nz/equipment/excavators/mini-excavator',
    });
    expect(script?.textContent).not.toMatch(/price|offers/i);
    const metadata = await productMetadata({
      params: Promise.resolve({ category: 'loaders', product: 'mini-excavator' }),
    });
    expect(metadata.alternates?.canonical).toBe('/equipment/excavators/mini-excavator');
    expect(metadata.openGraph?.images).toEqual([
      { url: front.url, width: 480, height: 360, alt: front.altText },
    ]);
  });

  it.each(['earthmoving', 'loaders'])(
    'moves to its own address when asked for under %s (308)',
    async (category) => {
      vi.mocked(getProduct).mockResolvedValue(mini);

      await expect(productPage(category, 'mini-excavator')).rejects.toMatchObject({
        digest: expect.stringMatching(
          /^NEXT_REDIRECT;replace;\/equipment\/excavators\/mini-excavator;308;/,
        ),
      });
    },
  );

  it('holds the booking form, but no band, price or cart, which the browser asks for', async () => {
    vi.mocked(getProduct).mockResolvedValue(mini);

    // What the server renders is what the cache keeps: the panel's effects only run in a browser.
    const html = renderToString(await productPage('excavators', 'mini-excavator'));

    expect(html).toContain('Book online');
    expect(html).toContain('<option value="auckland">Auckland</option>');
    expect(html).not.toMatch(
      /\$\d|Available for|Only a few|Not available|Add to cart|Sign in to book/,
    );
    expect(getShopCart).not.toHaveBeenCalled();
    expect(getPublicAvailability).not.toHaveBeenCalled();
    expect(getPublicBranch).not.toHaveBeenCalled();
  });

  it('is not found for a product the API does not have', async () => {
    vi.mocked(getProduct).mockResolvedValue(null);

    await expect(productPage('excavators', 'old-excavator')).rejects.toMatchObject({
      digest: expect.stringContaining('404'),
    });
  });
});

describe('a list of only what is free', () => {
  const dates = { branch: 'auckland', from: '2027-03-09T08:00', to: '2027-03-10T17:00' };

  it('asks for the free products with the dates and says how many there are', async () => {
    vi.mocked(findCategory).mockResolvedValue({
      category: earthmoving,
      parent: null,
      children: earthmoving.children,
    });
    vi.mocked(getBranches).mockResolvedValue([]);
    vi.mocked(searchPublicAvailableProducts).mockResolvedValue({
      status: 200,
      headers: new Headers(),
      data: { items: [miniSummary], page: 1, pageSize: 24, total: 30 },
    });

    render(
      await CategoryPage({
        params: Promise.resolve({ category: 'earthmoving' }),
        searchParams: Promise.resolve({ ...dates, hideNone: '1' }),
      }),
    );

    expect(screen.getByText('30 products are free for these dates.')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Next page' })).toHaveAttribute(
      'href',
      '/equipment/earthmoving?branch=auckland&from=2027-03-09T08%3A00&to=2027-03-10T17%3A00&hideNone=1&page=2',
    );
    expect(vi.mocked(searchPublicAvailableProducts).mock.calls[0]?.[0]).toMatchObject({
      ...dates,
      category: 'earthmoving',
      page: 1,
    });
    expect(getProducts).not.toHaveBeenCalled();
  });
});
