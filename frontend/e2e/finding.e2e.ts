import AxeBuilder from '@axe-core/playwright';
import type { APIRequestContext, Page } from '@playwright/test';
import { expect, start, storefrontTest as test, storefrontUrl } from './fixtures';

/**
 * Finding equipment (M18) on the storefront: a visitor searches from any page, sees "from" prices,
 * narrows a list to a branch and dates and sees the same band and price the booking panel then
 * shows, and, when a product is not free, is offered something else. It only reads, so it leaves
 * the shared cart alone. Without JavaScript the lists are still lists.
 */
test.use({ baseURL: storefrontUrl });

interface PublicProductSummary {
  slug: string;
  name: string;
  category: { slug: string; name: string };
}

interface Hours {
  dayOfWeek: string;
  opensAt: string;
  closesAt: string;
}

const weekday = (date: string) =>
  new Date(`${date}T00:00:00Z`).toLocaleDateString('en-NZ', { weekday: 'long', timeZone: 'UTC' });

/** Tuesday and Thursday of next week, which the app's clock (Tuesday 2 March 2027) has not reached. */
const pickupDate = '2027-03-09';
const returnDate = '2027-03-11';

/** Auckland's opening on the pickup day and closing on the return day, as the list form takes them. */
async function aucklandTimes(request: APIRequestContext) {
  const response = await request.get('/api/public/branches/auckland');
  expect(response.status()).toBe(200);
  const { openingHours } = (await response.json()) as { openingHours: Hours[] };
  const opens = openingHours.find((h) => h.dayOfWeek === weekday(pickupDate))?.opensAt;
  const closes = openingHours.find((h) => h.dayOfWeek === weekday(returnDate))?.closesAt;
  if (!opens || !closes) {
    throw new Error('Auckland is closed on the days the test needs.');
  }

  return { from: `${pickupDate}T${opens.slice(0, 5)}`, to: `${returnDate}T${closes.slice(0, 5)}` };
}

async function products(request: APIRequestContext): Promise<PublicProductSummary[]> {
  const response = await request.get('/api/public/products?pageSize=100');
  expect(response.status()).toBe(200);
  return ((await response.json()) as { items: PublicProductSummary[] }).items;
}

/** Fails the test if axe finds a serious or critical problem on the page as it is now. */
async function expectNoSeriousProblem(page: Page, what: string) {
  const results = await new AxeBuilder({ page })
    .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa'])
    .analyze();
  const serious = results.violations
    .filter((violation) => violation.impact === 'serious' || violation.impact === 'critical')
    .map((violation) => `${violation.id}: ${violation.help} (${violation.nodes.length})`);
  expect(serious, `axe on ${what}`).toEqual([]);
}

test('a visitor searches from the home page, narrows by branch and dates, and sees what the booking panel shows', async ({
  page,
  request,
}) => {
  await page.clock.install({ time: start });
  const times = await aucklandTimes(request);
  const [product] = await products(request);
  if (!product) {
    throw new Error('The seed has no active product.');
  }

  // Search from the header of the home page.
  const word = product.name.split(' ')[0] ?? product.name;
  await page.goto('/');
  const header = page.getByRole('banner').getByRole('search');
  await header.getByRole('searchbox', { name: 'Search the equipment' }).fill(word);
  await header.getByRole('button', { name: 'Search' }).click();
  await expect(page).toHaveURL(new RegExp(`/search\\?q=${encodeURIComponent(word)}$`));
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Search the equipment');
  const card = page
    .getByRole('article')
    .filter({ has: page.getByRole('link', { name: product.name, exact: true }) });
  await expect(card).toBeVisible();
  await expect(card.getByText(/^From \$[\d,]+\.\d{2} a day$/).first()).toBeVisible();
  await expect(page.locator('meta[name="robots"]')).toHaveAttribute('content', /noindex/);
  await expectNoSeriousProblem(page, 'the search page');

  // Narrow it to Auckland and the dates: the branch's hours decide the times.
  const form = page.getByRole('form', { name: 'What is free on these dates' });
  await form.getByLabel('Branch', { exact: true }).selectOption({ label: 'Auckland' });
  await form.getByLabel('Pickup date', { exact: true }).fill(pickupDate);
  await form.getByLabel('Return date', { exact: true }).fill(returnDate);
  // The branch's hours are read when it is chosen; asking too soon says so and asks again.
  await expect(async () => {
    await form.getByRole('button', { name: 'Show what is free' }).click();
    await expect(page).toHaveURL(/branch=auckland/, { timeout: 1000 });
  }).toPass();
  await expect(page).toHaveURL(new RegExp(`from=${encodeURIComponent(times.from)}`));
  const band = card.getByText(/for these dates\.$|^Only a few left/).first();
  await expect(band).toBeVisible();
  const shown = await band.textContent();
  const priceLine = card.getByText(/^\$[\d,]+\.\d{2} for one, for \d+ days? with tax$/);
  const price = await priceLine.textContent();

  // The product link carries the choice: the booking panel starts with it and says the same.
  await card.getByRole('link', { name: product.name, exact: true }).click();
  const panel = page.getByRole('region', { name: 'Book online' });
  await expect(panel.getByLabel('Branch', { exact: true })).toHaveValue('auckland');
  await expect(panel.getByLabel('Pickup date', { exact: true })).toHaveValue(pickupDate);
  await expect(panel.getByLabel('Return date', { exact: true })).toHaveValue(returnDate);
  const total = /^\$[\d,]+\.\d{2}/.exec(price ?? '')?.[0];
  await expect(panel.getByText(total ?? 'no price', { exact: true })).toBeVisible();
  const panelBand = shown?.startsWith('Only')
    ? 'Only a few left for these dates.'
    : 'Available for these dates.';
  await expect(panel.getByText(panelBand, { exact: true })).toBeVisible();
});

test('a list can hide what is not available, and says how many it hid', async ({
  page,
  request,
}) => {
  await page.clock.install({ time: start });
  const times = await aucklandTimes(request);
  const list = (await products(request)).slice(0, 24);
  const query = new URLSearchParams({ branch: 'auckland', from: times.from, to: times.to });
  for (const product of list) {
    query.append('product', product.slug);
  }

  const answers = await request.get(`/api/public/availability/products?${query.toString()}`);
  expect(answers.status()).toBe(200);
  const none = ((await answers.json()) as { band: string }[]).filter(
    (a) => a.band === 'None',
  ).length;
  const category = list[0]!.category;

  await page.goto(
    `/equipment/${category.slug}?branch=auckland&from=${times.from}&to=${times.to}&hideNone=1`,
  );

  await expect(page.getByText(/for these dates\.$|^Only a few left/).first()).toBeVisible();
  if (none > 0) {
    await expect(page.getByText(/hidden because/)).toBeVisible();
  }
  await expectNoSeriousProblem(page, 'a category with its dates');
});

test('a product that is not free offers other branches and days, and one can be taken', async ({
  page,
  request,
}) => {
  await page.clock.install({ time: start });
  const times = await aucklandTimes(request);

  // Find a product and a quantity that Auckland cannot give on those dates but something else can.
  let found: { product: PublicProductSummary; quantity: number } | null = null;
  for (const product of await products(request)) {
    for (let quantity = 2; quantity <= 20 && !found; quantity++) {
      const query = {
        branch: 'auckland',
        product: product.slug,
        quantity,
        from: times.from,
        to: times.to,
      };
      const here = await request.get('/api/public/availability', { params: query });
      const { band } = (await here.json()) as { band: string };
      if (band !== 'None') {
        continue;
      }

      const other = await request.get('/api/public/availability/alternatives', { params: query });
      if (((await other.json()) as unknown[]).length > 0) {
        found = { product, quantity };
      }
    }

    if (found) {
      break;
    }
  }

  if (!found) {
    throw new Error('No product is booked out at Auckland with something free nearby.');
  }

  await page.goto(
    `/equipment/${found.product.category.slug}/${found.product.slug}?branch=auckland&from=${times.from}&to=${times.to}&quantity=${found.quantity}`,
  );
  const panel = page.getByRole('region', { name: 'Book online' });
  await expect(panel.getByText(/^Not available for these dates/)).toBeVisible();
  const options = panel.getByRole('region', { name: 'Other options' });
  await expect(options).toBeVisible();
  await expectNoSeriousProblem(page, 'the booking panel with other options');

  // Taking one changes the panel to it, and it is free.
  await options.getByRole('button', { name: 'Use these dates' }).first().click();
  await expect(panel.getByText(/^(Available|Only a few left) for these dates\.$/)).toBeVisible();
  await expect(panel.getByText(/^Not available for these dates/)).toHaveCount(0);
});

test.describe('without JavaScript', () => {
  test.use({ javaScriptEnabled: false });

  test('the header search and the results are plain HTML', async ({ page, request }) => {
    const [product] = await products(request);
    if (!product) {
      throw new Error('The seed has no active product.');
    }

    const word = product.name.split(' ')[0] ?? product.name;
    await page.goto('/');
    const form = page.getByRole('banner').getByRole('search');
    await form.getByRole('searchbox', { name: 'Search the equipment' }).fill(word);
    await form.getByRole('button', { name: 'Search' }).click();

    await expect(page).toHaveURL(new RegExp(`/search\\?q=${encodeURIComponent(word)}$`));
    await expect(page.getByRole('link', { name: product.name, exact: true })).toBeVisible();
    await expect(
      page.getByText('Choosing dates to see what is free needs JavaScript.'),
    ).toBeVisible();
  });

  test('the new pages arrive whole', async ({ page }) => {
    for (const [path, heading] of [
      ['/how-hiring-works', 'How hiring works'],
      ['/deposits', 'Deposits and cancelling'],
    ] as const) {
      const response = await page.goto(path);
      expect(response?.status()).toBe(200);
      await expect(page.getByRole('heading', { level: 1 })).toHaveText(heading);
      await expect(page.locator('meta[property="og:image"]')).toHaveAttribute(
        'content',
        /og-default\.png$/,
      );
    }
  });
});

test('the default share card is served', async ({ request }) => {
  const response = await request.get('/og-default.png');

  expect(response.status()).toBe(200);
  expect(response.headers()['content-type']).toBe('image/png');
});
