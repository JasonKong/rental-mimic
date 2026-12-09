import { closeNotice, expect, test } from './fixtures';

const pickup = '2027-03-02T10:00';
const returnAt = '2027-03-04T16:00';

test('staff take an order from finding equipment to closing it', async ({ page, signIn }) => {
  await signIn('akl.staff@example.test');

  // Find equipment: what is free at Auckland for the period.
  await page.getByRole('menuitem', { name: 'Availability' }).click();
  await page.getByLabel('From', { exact: true }).fill(pickup);
  await page.getByLabel('To', { exact: true }).fill(returnAt);
  await page.getByLabel('Search products', { exact: true }).fill('loader');
  const free = page
    .getByRole('row')
    .filter({ has: page.getByRole('cell', { name: /^[1-9]\d* of \d+ free$/ }) });
  await expect(free.first()).toBeVisible();
  const product = (await free.first().getByRole('cell').first().innerText()).trim();

  // Quote: a new order for one of it.
  await page.goto('/orders/new');
  await page.getByRole('combobox', { name: 'Customer' }).click();
  await page.locator('.ant-select-item-option').first().click();
  await page.getByRole('button', { name: 'Next' }).click();
  await page.getByLabel('Pickup', { exact: true }).fill(pickup);
  await page.getByLabel('Return', { exact: true }).fill(returnAt);
  await page.getByRole('button', { name: 'Next' }).click();
  await page
    .getByRole('combobox', { name: 'Add a product' })
    .fill(product.split(' ')[0] ?? product);
  await page.locator(`.ant-select-item-option[title="${product}"]`).click();
  await expect(page.getByText(/^[1-9]\d* of \d+ free$/)).toBeVisible();
  await page.getByRole('button', { name: 'Next' }).click();
  await expect(page.getByText(/^Units held for this order until/)).toBeVisible();
  await page.getByRole('button', { name: 'Save as quote' }).click();

  const saved = await closeNotice(page, /Quote AKL01-\d{6} saved\./);
  const number = saved.match(/AKL01-\d{6}/)?.[0] ?? '';
  await expect(page).toHaveURL(/\/orders\/\d+$/);
  const status = page
    .locator('.ant-tag')
    .filter({ hasText: /^(Quote|Reserved|On rent|Returned|Closed)$/ });
  await expect(status).toHaveText('Quote');

  // Confirm: the order gets a unit.
  const actions = page.getByRole('group', { name: 'Order actions' });
  await actions.getByRole('button', { name: 'Confirm' }).click();
  await closeNotice(page, `Order ${number} confirmed.`);
  await expect(status).toHaveText('Reserved');

  // Check out: type the allocated tag.
  await actions.getByRole('button', { name: 'Check out' }).click();
  const checkOut = page.getByRole('dialog');
  const unit = checkOut.getByRole('group', { name: /, allocated [A-Z]{3}-\d{4}$/ });
  const tag = (await unit.getAttribute('aria-label'))?.match(/[A-Z]{3}-\d{4}$/)?.[0] ?? '';
  await unit.getByLabel('Tag', { exact: true }).fill(tag.toLowerCase());
  await checkOut.getByRole('button', { name: 'Check out' }).click();
  await closeNotice(page, `Order ${number} checked out.`);
  await expect(status).toHaveText('On rent');

  // Check in: the unit is back in good condition.
  await actions.getByRole('button', { name: 'Check in' }).click();
  const checkIn = page.getByRole('dialog');
  await expect(checkIn.getByRole('group', { name: new RegExp(`^${tag} `) })).toBeVisible();
  await checkIn.getByRole('button', { name: 'Check in' }).click();
  await closeNotice(page, `Order ${number} checked in.`);
  await expect(status).toHaveText('Returned');

  // The customer pays what the hire cost, at the branch. A closed order owes nothing (M16).
  const id = page.url().match(/\/orders\/(\d+)/)?.[1];
  const settlement = (await (await page.request.get(`/api/orders/${id}/settlement`)).json()) as {
    version: string;
    balance: { amount: string };
  };
  const paid = await page.request.post(`/api/orders/${id}/payments`, {
    headers: { 'If-Match': `"${settlement.version}"` },
    data: { kind: 'Payment', method: 'Cash', amount: Number(settlement.balance.amount) },
  });
  expect(paid.ok()).toBe(true);
  await page.reload();

  // Close: the totals become final.
  await actions.getByRole('button', { name: 'Close' }).click();
  await page.getByRole('button', { name: 'Close order' }).click();
  await closeNotice(page, `Order ${number} closed.`);
  await expect(status).toHaveText('Closed');
  await expect(actions.getByRole('button')).toHaveCount(0);
});
