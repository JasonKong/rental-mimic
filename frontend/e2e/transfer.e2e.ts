import type { APIRequestContext, Page } from '@playwright/test';
import { closeNotice, expect, signInApi, test } from './fixtures';

const dispatchAt = '2027-03-02T11:00';
const arriveAt = '2027-03-02T15:00';

interface Paged<T> {
  items: T[];
}

/** A product at the branch with a unit that can go at the dispatch, found through the API. */
async function unitToSend(request: APIRequestContext, branchId: number) {
  const search = (await (
    await request.get(
      `/api/availability/search?branchId=${branchId}&from=${dispatchAt}&to=${arriveAt}&pageSize=100`,
    )
  ).json()) as Paged<{ productId: number; sku: string; name: string; free: number }>;
  for (const product of search.items
    .filter((item) => item.free > 0)
    .sort((a, b) => b.free - a.free)) {
    const candidates = (await (
      await request.get(
        `/api/transfers/candidates?branchId=${branchId}&productId=${product.productId}&dispatchAt=${dispatchAt}`,
      )
    ).json()) as { assetTag: string; canGo: boolean }[];
    const unit = candidates.find((candidate) => candidate.canGo);
    if (unit) {
      return { sku: product.sku, label: `${product.sku} ${product.name}`, tag: unit.assetTag };
    }
  }

  throw new Error('No unit at the branch can go at the dispatch.');
}

/**
 * Picks an option of an antd select, typing first when given text. The option is looked for in
 * the select's own dropdown, found through the listbox the combobox controls: a dropdown that
 * is still closing shows the same options.
 */
async function choose(page: Page, combobox: string, option: string, text?: string) {
  const box = page.getByRole('combobox', { name: combobox, exact: true });
  await (text === undefined ? box.click() : box.fill(text));
  await expect(box).toHaveAttribute('aria-controls', /_list$/);
  const list = await box.getAttribute('aria-controls');
  await page
    .locator(`.ant-select-dropdown:has([id="${list}"]) .ant-select-item-option[title="${option}"]`)
    .click();
}

async function signOut(page: Page) {
  await page.getByRole('button', { name: 'Sign out' }).click();
  await expect(page.getByRole('button', { name: 'Sign in' })).toBeVisible();
}

test('a region manager requests a transfer, the source dispatches it and the destination receives it', async ({
  page,
  request,
  signIn,
}) => {
  await signInApi(request, 'admin@example.test');
  const branches = (await (await request.get('/api/branches?pageSize=100')).json()) as Paged<{
    id: number;
    code: string;
  }>;
  const auckland = branches.items.find((branch) => branch.code === 'AKL01');
  expect(auckland).toBeDefined();
  const { sku, label, tag } = await unitToSend(request, auckland?.id ?? 0);
  const status = page
    .locator('.ant-tag')
    .filter({ hasText: /^(Requested|In transit|Received|Cancelled)$/ });

  // Request: the North region's manager moves a unit from Auckland to Hamilton.
  await signIn('north.manager@example.test');
  await page.getByRole('menuitem', { name: 'Transfers' }).click();
  await page.getByRole('link', { name: /New transfer/ }).click();
  await choose(page, 'From', 'AKL01 Auckland');
  await choose(page, 'To', 'HLZ01 Hamilton');
  await page.getByLabel('Dispatch', { exact: true }).fill(dispatchAt);
  await page.getByLabel('Arrival', { exact: true }).fill(arriveAt);
  await choose(page, 'Product', label, sku);
  await page.getByRole('checkbox', { name: `Send ${tag}` }).check();
  await page.getByLabel('Note (optional)').fill('For the job in Hamilton');
  await page.getByRole('button', { name: 'Request transfer' }).click();

  const requested = await closeNotice(page, /Transfer TRF-\d{5,} requested\./);
  const number = requested.match(/TRF-\d{5,}/)?.[0] ?? '';
  await expect(page).toHaveURL(/\/transfers\/\d+$/);
  const url = page.url();
  await expect(status).toHaveText('Requested');
  await expect(page.getByRole('region', { name: 'Units' }).getByText(tag)).toBeVisible();

  // Dispatch: Auckland's staff send it.
  await signOut(page);
  await signIn('akl.staff@example.test');
  await page.goto(url);
  await page.getByRole('button', { name: 'Dispatch', exact: true }).click();
  await page.getByRole('button', { name: 'Dispatch units' }).click();
  await closeNotice(page, `Transfer ${number} dispatched.`);
  await expect(status).toHaveText('In transit');
  await expect(page.getByRole('button', { name: 'Receive', exact: true })).toHaveCount(0);

  // Receive: Hamilton's staff take it in, and the unit is theirs.
  await signOut(page);
  await signIn('hlz.staff@example.test');
  await page.goto('/board');
  await expect(
    page.getByRole('region', { name: 'Transfers in transit' }).getByRole('link', { name: number }),
  ).toBeVisible();
  await page.goto(url);
  await page.getByRole('button', { name: 'Receive', exact: true }).click();
  await page.getByRole('button', { name: 'Receive units' }).click();
  await closeNotice(page, `Transfer ${number} received.`);
  await expect(status).toHaveText('Received');

  const assets = (await (await request.get(`/api/assets?q=${tag}`)).json()) as Paged<{
    assetTag: string;
    branchCode: string;
  }>;
  expect(assets.items.find((asset) => asset.assetTag === tag)?.branchCode).toBe('HLZ01');
});
