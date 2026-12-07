import { expect, signInApi, test } from './fixtures';

const pickupAt = '2027-03-02T11:00';
const returnAt = '2027-03-04T16:00';

interface Paged<T> {
  items: T[];
}

test('a branch board shows another user’s order as it is confirmed, without reloading', async ({
  page,
  request,
  signIn,
}) => {
  // Auckland's staff have today's board open.
  await signIn('akl.staff@example.test');
  await page.goto('/board');
  await expect(page.getByText('Live', { exact: true })).toBeVisible();
  const pickups = page.getByRole('region', { name: 'Pickups' });

  // The North region's manager takes an order for pickup at Auckland today, through the API.
  await signInApi(request, 'north.manager@example.test');
  const branches = (await (await request.get('/api/branches?pageSize=100')).json()) as Paged<{
    id: number;
    code: string;
  }>;
  const auckland = branches.items.find((branch) => branch.code === 'AKL01')?.id ?? 0;
  const customers = (await (
    await request.get('/api/customers?active=true&pageSize=1')
  ).json()) as Paged<{
    id: number;
  }>;
  const products = (await (
    await request.get(
      `/api/availability/search?branchId=${auckland}&from=${pickupAt}&to=${returnAt}&pageSize=100`,
    )
  ).json()) as Paged<{ productId: number; free: number }>;
  const product = products.items.find((item) => item.free > 0);
  expect(product, 'A product has a free unit at Auckland').toBeDefined();

  const created = await request.post('/api/orders', {
    data: {
      branchId: auckland,
      customerId: customers.items[0]?.id,
      pickupAt,
      returnAt,
      lines: [{ productId: product?.productId, quantity: 1 }],
    },
  });
  expect(created.status()).toBe(201);
  const order = (await created.json()) as { id: number; number: string; version: string };
  await expect(pickups.getByRole('link', { name: order.number })).toHaveCount(0);

  const confirmed = await request.post(`/api/orders/${order.id}/confirm`, {
    data: {},
    headers: { 'If-Match': `"${order.version}"` },
  });
  expect(confirmed.status()).toBe(200);

  // The board reads itself again when the hub says so; its own refresh is a minute away.
  await expect(pickups.getByRole('link', { name: order.number })).toBeVisible();
});
