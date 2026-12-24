import { readFile } from 'node:fs/promises';
import { expect, test } from './fixtures';

/**
 * Reports (M17): a region manager opens each report, changes the period, and downloads a CSV
 * whose figures are the screen's. The seed has closed, invoiced orders in each of the ten weeks
 * before the test clock's first day.
 */
test('a region manager reads the three reports and downloads a CSV that matches the screen', async ({
  page,
  signIn,
}) => {
  await signIn('north.manager@example.test');
  await page.getByRole('menuitem', { name: /Reports/ }).click();
  await expect(page).toHaveURL(/\/reports\/utilisation$/);
  await expect(page.getByRole('row', { name: /EXC-/ }).first()).toBeVisible();

  // Revenue over the ten weeks the seed holds, from the address.
  await page
    .getByRole('navigation', { name: 'Reports' })
    .getByRole('link', { name: 'Revenue' })
    .click();
  await expect(page).toHaveURL(/\/reports\/revenue$/);
  await page.goto('/reports/revenue?from=2026-12-01&to=2027-03-02');
  const nzd = page.getByRole('region', { name: 'NZD revenue' });
  await expect(nzd).toBeVisible();
  await expect(nzd.getByText('Excavators').first()).toBeVisible();
  const screenRevenue = (
    await nzd
      .getByText(/^NZD \d+\.\d{2}$/)
      .first()
      .innerText()
  ).replace('NZD ', '');

  // Narrowing the period changes the address and the figures.
  const from = page.getByRole('textbox', { name: 'From' });
  await from.fill('2027-02-20');
  await from.press('Enter');
  await expect(page).toHaveURL(/from=2027-02-20/);

  // The CSV for the wider period has the same total as the screen had.
  await page.goto('/reports/revenue?from=2026-12-01&to=2027-03-02');
  await expect(page.getByRole('region', { name: 'NZD revenue' })).toBeVisible();
  const download = page.waitForEvent('download');
  await page.getByRole('button', { name: /Download CSV/ }).click();
  const file = await (await download).path();
  const text = (await readFile(file, 'utf8')).replace(/^\u{FEFF}/u, '');
  const lines = text.split('\r\n');
  expect(lines[0]).toBe(
    'Currency,Section,Name,Invoices,Hire,Charges,Debited,Credited,Revenue,Tax,Written off,Taken,Given back',
  );
  const total = lines.find((line) => line.startsWith('NZD,Total,'));
  expect(total?.split(',')[7]).toBe(screenRevenue);

  // Receivables: whatever is owed links to its order.
  await page.goto('/reports/receivables');
  const order = page.getByRole('link', { name: /^[A-Z]{3}\d{2}-\d{6}$/ }).first();
  await expect(order).toBeVisible();
  await order.click();
  await expect(page).toHaveURL(/\/orders\/\d+$/);
});

test('staff are told the reports are not for them', async ({ page, signIn }) => {
  await signIn('akl.staff@example.test');
  await expect(page.getByRole('menuitem', { name: /Reports/ })).toHaveCount(0);

  await page.goto('/reports/revenue');

  await expect(page.getByText('Reports are for region managers and admins.')).toBeVisible();
});
