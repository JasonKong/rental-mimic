import { closeNotice, expect, test } from './fixtures';

/**
 * Repairs (M20). A unit sent for repair leaves the free count and shows in its branch's Repairs
 * tab; closing the repair as repaired with a cost brings it back and puts the cost in the report.
 */
interface Due {
  assetId: number;
  assetTag: string;
  productId: number;
}

test('a repair takes a unit out of the free count until it is closed, and its cost is reported', async ({
  page,
  signIn,
}) => {
  await signIn('admin@example.test');

  const branches = (await (await page.request.get('/api/branches?pageSize=100')).json()) as {
    items: { id: number; code: string }[];
  };
  const branch = branches.items.find((b) => b.code === 'AKL01')?.id ?? 0;
  const due = (await (
    await page.request.get(`/api/branches/${branch}/service-due`)
  ).json()) as Due[];
  const unit = due.at(-1);
  if (!unit) {
    throw new Error('The seed has no unit due for service at Auckland.');
  }

  // A Thursday in June, 8 am to 5 pm, which the seed's orders and blocks have not reached.
  const free = async () => {
    const response = await page.request.get('/api/availability', {
      params: {
        branchId: branch,
        productId: unit.productId,
        from: '2027-06-10T08:00',
        to: '2027-06-10T17:00',
      },
    });
    expect(response.status()).toBe(200);
    return ((await response.json()) as { free: number }).free;
  };
  const before = await free();

  const opened = await page.request.post(`/api/assets/${unit.assetId}/repairs`, {
    data: { description: 'Hydraulic leak found in the e2e test' },
  });
  expect(opened.status()).toBe(201);
  expect(await free()).toBe(before - 1);

  // The branch's Repairs tab lists it as open; the free count above already dropped.
  await page.goto(`/branches/${branch}?tab=repairs`);
  const row = page.getByRole('row').filter({ hasText: unit.assetTag });
  await expect(row.getByText('Hydraulic leak found in the e2e test')).toBeVisible();
  await row.getByRole('button', { name: 'Close repair' }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByLabel('Cost (NZD, before tax)').fill('123.45');
  await dialog.getByLabel('Note').fill('New seal fitted');
  await dialog.getByRole('button', { name: 'Close repair' }).click();
  await closeNotice(page, `${unit.assetTag} is back in service.`);
  expect(await free()).toBe(before);

  // The report counts the repair and its cost.
  await page.goto('/reports/repairs?from=2027-03-01&to=2027-03-31');
  await expect(page.getByText('NZD 123.45').first()).toBeVisible();
});

test('a repair booked for later is started from the branch and closed', async ({
  page,
  signIn,
}) => {
  await signIn('admin@example.test');

  const branches = (await (await page.request.get('/api/branches?pageSize=100')).json()) as {
    items: { id: number; code: string }[];
  };
  const branch = branches.items.find((b) => b.code === 'AKL01')?.id ?? 0;
  const due = (await (
    await page.request.get(`/api/branches/${branch}/service-due`)
  ).json()) as Due[];
  const unit = due.at(-2);
  if (!unit) {
    throw new Error('The seed has too few units due for service at Auckland.');
  }

  await page.goto(`/assets/${unit.assetId}`);
  await page.getByRole('button', { name: 'Send for repair' }).click();
  const booking = page.getByRole('dialog');
  await booking.getByText('Book for later').click();
  await booking.getByLabel('What is wrong').fill('Annual refit in the e2e test');
  await booking.getByLabel('Starts (branch time)').fill('2027-07-06T08:00');
  await booking.getByLabel('Days').fill('2');
  await booking.getByRole('button', { name: 'Book the repair' }).click();
  await closeNotice(page, `A repair of ${unit.assetTag} is booked.`);

  await page.goto(`/branches/${branch}?tab=repairs`);
  await page.getByText('Booked', { exact: true }).click();
  const row = page.getByRole('row').filter({ hasText: unit.assetTag });
  await row.getByRole('button', { name: 'Start' }).click();
  await closeNotice(page, `${unit.assetTag} is under repair.`);

  await page.getByText('Open', { exact: true }).click();
  await row.getByRole('button', { name: 'Close repair' }).click();
  await page.getByRole('dialog').getByRole('button', { name: 'Close repair' }).click();
  await closeNotice(page, `${unit.assetTag} is back in service.`);
});
