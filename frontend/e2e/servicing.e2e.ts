import type { APIRequestContext } from '@playwright/test';
import { closeNotice, expect, mailpitUrl, test } from './fixtures';

/**
 * Reminders and servicing (M19). A branch books a service of a unit that is due and the unit is no
 * longer free for that time; a reserved order whose pickup is within a day gets its reminder email
 * once, however many times the reminder job runs (compose.e2e.yaml runs it every minute).
 */
const customer = { email: 'accounts@totara-earthworks.example', name: 'Totara Earthworks' };

interface Due {
  assetId: number;
  assetTag: string;
  productId: number;
}

/** How many emails to `to` with this subject name the order, read from Mailpit's API. */
async function reminders(request: APIRequestContext, to: string, subject: string, number: string) {
  const search = await request.get(`${mailpitUrl}/api/v1/search`, {
    params: { query: `to:${to}` },
  });
  const { messages } = (await search.json()) as { messages: { ID: string; Subject: string }[] };
  let count = 0;
  for (const message of messages.filter((m) => m.Subject === subject)) {
    const body = (await (
      await request.get(`${mailpitUrl}/api/v1/message/${message.ID}`)
    ).json()) as {
      Text: string;
    };
    if (body.Text.includes(number)) {
      count += 1;
    }
  }

  return count;
}

test('a booked service takes the unit out of the free count, and a reminder is emailed once', async ({
  page,
  request,
  signIn,
}) => {
  // The reminder job runs every minute and the test waits for two runs.
  test.setTimeout(300_000);
  // Mailpit keeps the emails of earlier runs, whose order numbers repeat: start from none.
  await request.delete(`${mailpitUrl}/api/v1/search`, {
    params: { query: `to:${customer.email}` },
  });

  await signIn('admin@example.test');

  // A unit of Auckland that is due: the seed's units were acquired years ago.
  const branches = (await (await page.request.get('/api/branches?pageSize=100')).json()) as {
    items: { id: number; code: string }[];
  };
  const branch = branches.items.find((b) => b.code === 'AKL01')?.id ?? 0;
  const due = (await (
    await page.request.get(`/api/branches/${branch}/service-due`)
  ).json()) as Due[];
  const unit = due[0];
  if (!unit) {
    throw new Error('The seed has no unit due for service at Auckland.');
  }

  // A Wednesday in June, 8 am to 5 pm, which the seed's orders and blocks have not reached.
  const free = async () => {
    const response = await page.request.get('/api/availability', {
      params: {
        branchId: branch,
        productId: unit.productId,
        from: '2027-06-09T08:00',
        to: '2027-06-09T17:00',
      },
    });
    expect(response.status()).toBe(200);
    return ((await response.json()) as { free: number }).free;
  };
  const before = await free();

  await page.goto(`/branches/${branch}?tab=service`);
  const row = page.getByRole('row').filter({ hasText: unit.assetTag });
  await row.getByRole('button', { name: 'Book service' }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByLabel('Starts').fill('2027-06-09T08:00');
  await dialog.getByLabel('Ends').fill('2027-06-09T17:00');
  await dialog.getByRole('button', { name: 'Book', exact: true }).click();
  await closeNotice(page, `Service of ${unit.assetTag} booked.`);
  await expect(row.getByText(/^Booked /)).toBeVisible();
  expect(await free()).toBe(before - 1);

  // The same unit cannot be booked again over the same time.
  await row.getByRole('button', { name: 'Book service' }).click();
  const again = page.getByRole('dialog');
  await again.getByLabel('Starts').fill('2027-06-09T08:00');
  await again.getByLabel('Ends').fill('2027-06-09T17:00');
  await again.getByRole('button', { name: 'Book', exact: true }).click();
  await expect(again.getByText(/^Booked: /)).toBeVisible();
  await again.getByRole('button', { name: 'Cancel' }).click();

  // A reserved order for the customer, picked up tomorrow at 9 am.
  await page.goto('/orders/new');
  await page.getByRole('combobox', { name: 'Branch' }).click();
  await page.locator('.ant-select-item-option', { hasText: 'AKL01' }).click();
  await page.getByRole('combobox', { name: 'Customer' }).fill('Totara');
  await page.locator('.ant-select-item-option', { hasText: customer.name }).first().click();
  await page.getByRole('button', { name: 'Next' }).click();
  await page.getByLabel('Pickup', { exact: true }).fill('2027-03-03T09:00');
  await page.getByLabel('Return', { exact: true }).fill('2027-03-04T16:00');
  await page.getByRole('button', { name: 'Next' }).click();
  await page.getByRole('combobox', { name: 'Add a product' }).fill('loader');
  await page.locator('.ant-select-item-option').first().click();
  await expect(page.getByText(/^[1-9]\d* of \d+ free$/)).toBeVisible();
  await page.getByRole('button', { name: 'Next' }).click();
  await page.getByRole('button', { name: 'Save as quote' }).click();
  const number =
    (await closeNotice(page, /Quote AKL01-\d{6} saved\./)).match(/AKL01-\d{6}/)?.[0] ?? '';
  await page
    .getByRole('group', { name: 'Order actions' })
    .getByRole('button', { name: 'Confirm' })
    .click();
  await closeNotice(page, `Order ${number} confirmed.`);

  // The job runs every minute: the reminder arrives, and stays one after the next runs.
  const subject = 'Pick up your hire from Mimic Hire Auckland tomorrow';
  await expect
    .poll(() => reminders(request, customer.email, subject, number), { timeout: 150_000 })
    .toBe(1);
  await page.reload();
  const section = page.getByRole('region', { name: 'Reminders' });
  await expect(section.getByText(/pickup/i)).toBeVisible({ timeout: 15_000 });
  await page.waitForTimeout(70_000);
  expect(await reminders(request, customer.email, subject, number)).toBe(1);

  // The order held the loaders for the next days; later tests need them, so cancel it.
  await page
    .getByRole('group', { name: 'Order actions' })
    .getByRole('button', { name: 'Cancel order' })
    .click();
  await page.getByRole('dialog').getByRole('button', { name: 'Cancel order' }).click();
  await closeNotice(page, `Order ${number} cancelled.`);
});
