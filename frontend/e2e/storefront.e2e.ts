import AxeBuilder from '@axe-core/playwright';
import { test as base, type APIRequestContext } from '@playwright/test';
import { expect, password, start } from './fixtures';

/** The storefront's image, which scripts/e2e.sh starts beside the app. */
const storefront = process.env.E2E_STOREFRONT_URL ?? 'http://localhost:8280';
const backOffice = process.env.E2E_BASE_URL ?? 'http://localhost:8180';

interface PublicProductSummary {
  slug: string;
  name: string;
  description: string;
  category: { slug: string; name: string };
}

/**
 * The storefront's pages, with the same check as the back office's: nothing may be blocked by the
 * content security policy. The browser keeps its own clock: the storefront shows nothing that
 * depends on the browser's day.
 */
const test = base.extend({
  page: async ({ page }, use) => {
    const blocked: string[] = [];
    page.on('console', (message) => {
      if (message.type() === 'error' && message.text().includes('Content Security Policy')) {
        blocked.push(message.text());
      }
    });
    await use(page);
    expect(blocked, 'Nothing is blocked by the content security policy').toEqual([]);
  },
});

test.use({ baseURL: storefront });

/** The first active product in name order, as the public API lists it. */
async function firstProduct(request: APIRequestContext): Promise<PublicProductSummary> {
  const response = await request.get('/api/public/products?pageSize=1');
  expect(response.status()).toBe(200);
  const [product] = ((await response.json()) as { items: PublicProductSummary[] }).items;
  if (product === undefined) {
    throw new Error('The seed has no active product.');
  }

  return product;
}

const productPath = (product: PublicProductSummary) =>
  `/equipment/${product.category.slug}/${product.slug}`;

test.describe('without JavaScript', () => {
  test.use({ javaScriptEnabled: false });

  test('a product page arrives whole, with its structured data and no price', async ({
    page,
    request,
  }) => {
    const product = await firstProduct(request);

    const response = await page.goto(productPath(product));

    expect(response?.status()).toBe(200);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(product.name);
    if (product.description) {
      await expect(page.getByText(product.description, { exact: true })).toBeVisible();
    }
    await expect(page.getByRole('heading', { name: 'Specifications' })).toBeVisible();
    const data = JSON.parse(
      (await page.locator('script[type="application/ld+json"]').textContent()) ?? '',
    ) as Record<string, unknown>;
    expect(data).toMatchObject({
      '@context': 'https://schema.org',
      '@type': 'Product',
      name: product.name,
      url: `${storefront}${productPath(product)}`,
    });
    expect(data).not.toHaveProperty('offers');
    await expect(page.locator('link[rel="canonical"]')).toHaveAttribute(
      'href',
      `${storefront}${productPath(product)}`,
    );
  });

  test('a category lists its products, and its search is a plain form', async ({
    page,
    request,
  }) => {
    const product = await firstProduct(request);
    await page.goto('/equipment');
    await page.getByRole('link', { name: product.category.name, exact: true }).click();
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(product.category.name);
    await expect(page.getByRole('link', { name: product.name, exact: true })).toBeVisible();

    const word = product.name.split(' ')[0] ?? product.name;
    await page.getByRole('searchbox').fill(word);
    await page.getByRole('button', { name: 'Search' }).click();

    await expect(page).toHaveURL(new RegExp(`\\?q=${encodeURIComponent(word)}$`));
    await expect(page.getByText(new RegExp(`match "${word}"\\.$`))).toBeVisible();
    await expect(page.getByRole('link', { name: product.name, exact: true })).toBeVisible();
  });

  test('a page that is not there answers 404, with its title and noindex', async ({ page }) => {
    const response = await page.goto('/equipment/no-such-category');

    // Next.js sends a page that calls notFound() as an empty shell for the browser to draw, so
    // without JavaScript only the status and the head say what happened.
    expect(response?.status()).toBe(404);
    await expect(page).toHaveTitle('Page not found · Mimic Hire');
    await expect(page.locator('meta[name="robots"]')).toHaveAttribute('content', /noindex/);
  });
});

test('a page that is not there says so once the browser draws it', async ({ page }) => {
  const response = await page.goto('/equipment/excavators/no-such-product');

  expect(response?.status()).toBe(404);
  await expect(page.getByRole('heading', { name: 'Page not found' })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Browse equipment' })).toBeVisible();
});

test('a product renamed in the back office shows its new name on the storefront within seconds', async ({
  page,
  browser,
}) => {
  const product = await firstProduct(page.request);
  const heading = page.getByRole('heading', { level: 1 });
  // Read once, so the storefront has the product's page data cached.
  await page.goto(productPath(product));
  await expect(heading).toHaveText(product.name);

  const staff = await browser.newContext({ baseURL: backOffice });
  const office = await staff.newPage();
  await office.clock.install({ time: start });
  await office.goto('/sign-in');
  await office.getByLabel('Email', { exact: true }).fill('admin@example.test');
  await office.getByLabel('Password', { exact: true }).fill(password());
  await office.getByRole('button', { name: 'Sign in' }).click();
  await expect(office.getByRole('heading', { name: /^Welcome, / })).toBeVisible();
  const found = (await (
    await office.request.get(`/api/products?q=${encodeURIComponent(product.name)}&pageSize=20`)
  ).json()) as { items: { id: number; name: string }[] };
  const id = found.items.find((each) => each.name === product.name)?.id;
  expect(id, `The back office lists ${product.name}`).toBeDefined();

  const rename = async (name: string) => {
    await office.goto(`/catalogue/products/${id}`);
    await office.getByLabel('Name', { exact: true }).fill(name);
    await office.getByRole('button', { name: 'Save', exact: true }).click();
    await expect(office.getByText(/^Product .+ saved\.$/)).toBeVisible();
  };

  const renamed = `${product.name} (renamed)`;
  await rename(renamed);

  // The API tells the storefront within a few seconds; otherwise its cached read lasts an hour.
  await expect
    .poll(
      async () => {
        await page.reload();
        return heading.textContent();
      },
      { timeout: 15_000, intervals: [500, 1_000] },
    )
    .toBe(renamed);

  await rename(product.name);
  await expect
    .poll(
      async () => {
        await page.reload();
        return heading.textContent();
      },
      { timeout: 15_000, intervals: [500, 1_000] },
    )
    .toBe(product.name);
  await staff.close();
});

test('axe finds no serious problem on any page', async ({ page, request }) => {
  const product = await firstProduct(request);
  const branches = (await (await request.get('/api/public/branches')).json()) as {
    slug: string;
  }[];
  const categories = (await (await request.get('/api/public/categories')).json()) as {
    slug: string;
  }[];
  const pages = [
    '/',
    '/equipment',
    `/equipment/${categories[0]?.slug}`,
    `/equipment/${product.category.slug}`,
    `/equipment/${product.category.slug}?q=no-such-thing`,
    productPath(product),
    '/branches',
    `/branches/${branches[0]?.slug}`,
    '/privacy',
    '/terms',
    '/equipment/no-such-category',
  ];

  for (const path of pages) {
    await page.goto(path);
    const results = await new AxeBuilder({ page })
      .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa'])
      .analyze();
    const serious = results.violations
      .filter((violation) => violation.impact === 'serious' || violation.impact === 'critical')
      .map((violation) => `${violation.id}: ${violation.help} (${violation.nodes.length})`);
    expect(serious, `axe on ${path}`).toEqual([]);
  }
});
