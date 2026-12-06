import { expect, signInApi, test } from './fixtures';

interface Page<T> {
  items: T[];
}

test('staff cannot reach another branch’s orders or board', async ({ page, request, signIn }) => {
  // Hamilton and one of its orders, found as the admin.
  await signInApi(request, 'admin@example.test');
  const branches = (await (await request.get('/api/branches?pageSize=100')).json()) as Page<{
    id: number;
    code: string;
  }>;
  const hamilton = branches.items.find((branch) => branch.code === 'HLZ01');
  expect(hamilton).toBeDefined();
  const orders = (await (
    await request.get(`/api/orders?branchId=${hamilton?.id}&pageSize=1`)
  ).json()) as Page<{ id: number; number: string }>;
  const order = orders.items[0];
  expect(order?.number).toMatch(/^HLZ01-/);

  await signIn('akl.staff@example.test');

  await page.goto(`/orders/${order?.id}`);
  await expect(page.getByText('Not found')).toBeVisible();

  await page.goto(`/board?branchId=${hamilton?.id}`);
  await expect(page.getByText('Not allowed')).toBeVisible();
  await expect(page.getByTitle('HLZ01 Hamilton')).toBeVisible();

  await page.goto('/orders');
  const numbers = page.getByRole('link', { name: /^[A-Z]{3}\d{2}-\d{6}$/ });
  await expect(numbers.first()).toBeVisible();
  for (const text of await numbers.allInnerTexts()) {
    expect(text).toMatch(/^AKL01-/);
  }
});
