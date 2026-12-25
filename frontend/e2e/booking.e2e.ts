import AxeBuilder from '@axe-core/playwright';
import type { APIRequestContext, Page } from '@playwright/test';
import {
  closeNotice,
  emailText,
  expect,
  password,
  start,
  storefrontTest as test,
  storefrontUrl,
} from './fixtures';

/**
 * Online booking (M13) and its deposit (M14), with the fake payment provider: the seeded customer
 * login books on the storefront, pays the deposit on the provider's test page, reads the
 * confirmation in Mailpit, and Auckland's staff see the deposit paid and hand the equipment over in
 * the back office; another booking is cancelled online; a third is paid from its own page,
 * cancelled, and refunded by the deposit job. They use the login's one cart, and Playwright runs
 * the tests one at a time. The browser's clock starts with the app's, so a hold's time left reads
 * as the customer would see it. No Stripe key is needed.
 */
const backOffice = process.env.E2E_BASE_URL ?? 'http://localhost:8180';

/** The made-up account customer with a discount, whose confirmed login the seed adds. */
const customer = { email: 'accounts@totara-earthworks.example', name: 'Totara Earthworks Ltd' };

test.use({ baseURL: storefrontUrl });

interface PublicProductSummary {
  slug: string;
  name: string;
  category: { slug: string; name: string };
}

/**
 * The first product by name that Auckland has free with room to spare over the period, and a price
 * for, as the public API answers: the other tests' orders then still find units.
 */
async function bookableProduct(
  request: APIRequestContext,
  from: string,
  to: string,
): Promise<PublicProductSummary> {
  const response = await request.get('/api/public/products?pageSize=100');
  expect(response.status()).toBe(200);
  const { items } = (await response.json()) as { items: PublicProductSummary[] };
  for (const product of items) {
    const answer = await request.get('/api/public/availability', {
      params: { branch: 'auckland', product: product.slug, quantity: 1, from, to },
    });
    expect(answer.status()).toBe(200);
    const { band, price } = (await answer.json()) as { band: string; price: unknown };
    if (band === 'Available' && price) {
      return product;
    }
  }

  throw new Error(`Auckland has no product free from ${from} to ${to}.`);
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

/** An amount as the storefront shows it, such as "$1,234.50", as the API writes it: 1234.50. */
const amountOf = (shown: string) => shown.replace(/[$,]/g, '');

test('a customer books on the storefront, reads the confirmation, and staff hand the equipment over', async ({
  page,
  request,
  browser,
}) => {
  await page.clock.install({ time: start });
  // Today at Auckland, so that staff can check it out today.
  const pickup = { date: '2027-03-02', time: '15:00' };
  const giveBack = { date: '2027-03-04', time: '16:00' };
  const product = await bookableProduct(
    request,
    `${pickup.date}T${pickup.time}`,
    `${giveBack.date}T${giveBack.time}`,
  );

  // Browse: the product's category, then a search in it.
  await page.goto('/equipment');
  await page.getByRole('link', { name: product.category.name, exact: true }).click();
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(product.category.name);
  const search = page.getByRole('main').getByRole('search');
  await search.getByRole('searchbox').fill(product.name);
  await search.getByRole('button', { name: 'Search' }).click();
  await page.getByRole('link', { name: product.name, exact: true }).click();
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(product.name);

  // Choose the branch and the dates while signed out: the band and the list price show.
  const panel = page.getByRole('region', { name: 'Book online' });
  await expect(panel.getByRole('link', { name: 'Sign in to book' })).toBeVisible();
  await panel.getByLabel('Branch', { exact: true }).selectOption({ label: 'Auckland' });
  await panel.getByLabel('Pickup date', { exact: true }).fill(pickup.date);
  await panel.getByLabel('Pickup time', { exact: true }).fill(pickup.time);
  await panel.getByLabel('Return date', { exact: true }).fill(giveBack.date);
  await panel.getByLabel('Return time', { exact: true }).fill(giveBack.time);
  await expect(panel.getByText(/^List price for one, charged for /)).toBeVisible();

  // Sign in, and come back to the same choice.
  await panel.getByRole('link', { name: 'Sign in to book' }).click();
  await expect(page).toHaveURL(/\/account\/sign-in\?next=/);
  await page.getByLabel('Email', { exact: true }).fill(customer.email);
  await page.getByLabel('Password', { exact: true }).fill(password());
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(product.name);
  await expect(panel.getByLabel('Branch', { exact: true })).toHaveValue('auckland');
  await expect(panel.getByLabel('Pickup date', { exact: true })).toHaveValue(pickup.date);
  await expect(panel.getByLabel('Pickup time', { exact: true })).toHaveValue(pickup.time);
  await expect(panel.getByLabel('Return date', { exact: true })).toHaveValue(giveBack.date);
  await expect(panel.getByLabel('Return time', { exact: true })).toHaveValue(giveBack.time);
  await expect(panel.getByText(/^List price for one, charged for /)).toBeVisible();

  // Add to the cart, from the keyboard: the units are held for the customer.
  await panel.getByRole('button', { name: 'Add to cart' }).press('Enter');
  await expect(panel.getByRole('status')).toContainText('Added to your cart.');
  await expectNoSeriousProblem(page, 'the product page with its booking panel');
  await panel.getByRole('link', { name: 'Go to your cart' }).click();

  // The cart: the line held, the customer's discount, and the total to pay at the branch.
  await expect(page.getByRole('heading', { name: 'In your cart' })).toBeVisible();
  await expect(page.getByRole('listitem').filter({ hasText: product.name })).toBeVisible();
  await expect(page.getByText(/^Your discount \(/)).toBeVisible();
  const pay = page.getByText(/^You pay \$[\d,]+\.\d{2} at Auckland when you pick up\./);
  await expect(pay).toBeVisible();
  const total = (await pay.innerText()).match(/\$[\d,]+\.\d{2}/)?.[0] ?? '';
  await expectNoSeriousProblem(page, 'the cart');

  // Place the order, from the keyboard: it is reserved at once, and its deposit (M14) is paid on
  // the payment provider's page, here the fake provider's test page.
  await page.getByRole('button', { name: 'Place my order' }).press('Enter');
  await expect(page).toHaveURL(/\/fake-checkout\/cs_fake_[0-9a-f]+$/);
  await expect(page.getByText(/^Test payment page\./)).toBeVisible();
  const forBooking = page.getByText(/^Deposit for Mimic Hire booking AKL01-\d{6}$/);
  const number = /AKL01-\d{6}/.exec(await forBooking.innerText())?.[0] ?? '';
  const depositShown = page
    .getByText('Amount', { exact: true })
    .locator('xpath=following-sibling::dd[1]');
  await expect(depositShown).toHaveText(/^\$[\d,]+\.\d{2}$/);
  const deposit = await depositShown.innerText();
  await expectNoSeriousProblem(page, 'the test payment page');
  await page.getByRole('button', { name: `Pay ${deposit}` }).press('Enter');

  // Back on the order: the provider's event has recorded the deposit paid, and the page says
  // what is left to pay at the branch.
  await expect(page).toHaveURL(new RegExp(`/account/orders/${number}\\?paid=1$`));
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(`Order ${number}`);
  await expect(
    page.getByText('Thank you: your deposit is paid, and the equipment is reserved for you.'),
  ).toBeVisible();
  const depositSection = page.getByRole('region', { name: 'Deposit' });
  await expect(
    depositSection.getByText('Status', { exact: true }).locator('xpath=following-sibling::dd[1]'),
  ).toHaveText('Paid');
  await expect(
    page.getByText('Total', { exact: true }).locator('xpath=following-sibling::dd[1]'),
  ).toHaveText(total);
  await expect(
    page.getByText('Deposit, paid online').locator('xpath=following-sibling::dd[1]'),
  ).toHaveText(`−${deposit}`);
  await expectNoSeriousProblem(page, 'the order just placed');

  // The confirmation email says what, where, when and how much, and the deposit to pay first.
  const email = await emailText(request, customer.email, `Your Mimic Hire booking ${number}`);
  expect(email).toContain(`Booking ${number} is reserved for you`);
  expect(email).toContain(`pay the deposit of ${amountOf(deposit)} NZD by`);
  expect(email).toContain('Branch: Auckland');
  expect(email).toContain(`Total: ${amountOf(total)} NZD`);
  expect(email).toContain(`/account/orders/${number}`);

  // Auckland's staff find it among the online orders and hand the unit over.
  const staff = await browser.newContext({ baseURL: backOffice });
  const office = await staff.newPage();
  await office.clock.install({ time: start });
  await office.goto('/sign-in');
  await office.getByLabel('Email', { exact: true }).fill('akl.staff@example.test');
  await office.getByLabel('Password', { exact: true }).fill(password());
  await office.getByRole('button', { name: 'Sign in' }).click();
  await expect(office.getByRole('heading', { name: /^Welcome, / })).toBeVisible();
  await office.goto('/orders?source=Online');
  await office.getByRole('link', { name: number, exact: true }).click();
  await expect(office).toHaveURL(/\/orders\/\d+$/);
  await expect(office.locator('.ant-tag').filter({ hasText: /^Online$/ })).toBeVisible();
  await expect(office.getByText(`Online customer (${customer.name})`).first()).toBeVisible();
  const status = office
    .locator('.ant-tag')
    .filter({ hasText: /^(Quote|Reserved|On rent|Returned|Closed)$/ });
  await expect(status).toHaveText('Reserved');

  // Staff see the deposit paid, and what is left to take at the counter.
  const officeDeposit = office.getByRole('region', { name: 'Deposit' });
  await expect(officeDeposit.locator('.ant-tag')).toHaveText('Paid');
  await expect(officeDeposit).toContainText(`NZD ${amountOf(deposit)}`);
  await expect(officeDeposit).toContainText('Test provider: no money moves');
  await expect(
    office.getByRole('region', { name: 'History' }).getByText('Deposit paid'),
  ).toBeVisible();

  await office
    .getByRole('group', { name: 'Order actions' })
    .getByRole('button', { name: 'Check out' })
    .click();
  const checkOut = office.getByRole('dialog');
  const unit = checkOut.getByRole('group', { name: /, allocated [A-Z]{3}-\d{4}$/ });
  const tag = (await unit.getAttribute('aria-label'))?.match(/[A-Z]{3}-\d{4}$/)?.[0] ?? '';
  await unit.getByLabel('Tag', { exact: true }).fill(tag);
  await checkOut.getByRole('button', { name: 'Check out' }).click();
  await closeNotice(office, `Order ${number} checked out.`);
  await expect(status).toHaveText('On rent');
  await staff.close();

  // The customer sees it on hire, and no longer cancellable online.
  await page.reload();
  await expect(page.getByText('On hire', { exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Cancel this order' })).toHaveCount(0);
});

test('a customer cancels an online booking while it is early enough', async ({ page, request }) => {
  await page.clock.install({ time: start });
  // A fortnight ahead: cancelling online is open until 24 hours before the pickup.
  const from = '2027-03-16T08:00';
  const to = '2027-03-18T16:00';
  const product = await bookableProduct(request, from, to);

  // Booked through the API, as the storefront's pages do; the test above books through the pages.
  // The page's own requests share its cookies, so the page is signed in too.
  const shop = page.request;
  const login = await shop.post(`${storefrontUrl}/api/shop/auth/login`, {
    data: { email: customer.email, password: password() },
  });
  expect(login.status()).toBe(200);
  const added = await shop.post(`${storefrontUrl}/api/shop/cart/lines`, {
    data: { product: product.slug, quantity: 1, branch: 'auckland', pickupAt: from, returnAt: to },
  });
  expect(added.status()).toBe(200);
  const cart = (await added.json()) as { version: string; price: { total: { amount: string } } };
  const placed = await shop.post(`${storefrontUrl}/api/shop/orders`, {
    data: { expectedTotal: cart.price.total.amount },
    headers: { 'If-Match': `"${cart.version}"`, 'Idempotency-Key': crypto.randomUUID() },
  });
  expect(placed.status()).toBe(201);
  const { number } = (await placed.json()) as { number: string };

  // The customer's orders list it; its page says until when it can be cancelled.
  await page.goto('/account/orders');
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Your orders');
  const row = page.getByRole('row').filter({ has: page.getByRole('link', { name: number }) });
  await expect(row).toContainText('Reserved');
  await expectNoSeriousProblem(page, 'the orders list');
  await row.getByRole('link', { name: number, exact: true }).click();
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(`Order ${number}`);
  await expect(
    page.getByText(
      'You can cancel this order online until Monday, 15 March 2027, 8:00 am, 24 hours before the pickup.',
    ),
  ).toBeVisible();
  await expectNoSeriousProblem(page, 'an order that can be cancelled');

  // Cancel from the keyboard: the question takes the focus, and nothing happens until it is answered.
  await page.getByRole('button', { name: 'Cancel this order' }).press('Enter');
  const question = page.getByRole('group', { name: new RegExp(`^Cancel order ${number}\\?`) });
  await expect(question).toBeFocused();
  await question.getByRole('button', { name: 'Yes, cancel it' }).press('Enter');
  await expect(page.getByRole('status')).toHaveText(
    'Your order is cancelled. We have emailed you to say so.',
  );
  await expect(page.getByText('Cancelled', { exact: true })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Cancelling' })).toHaveCount(0);

  const email = await emailText(
    request,
    customer.email,
    `Your Mimic Hire booking ${number} is cancelled`,
  );
  expect(email).toContain(`Booking ${number} at Auckland`);

  // The units are free again for anyone.
  const again = await request.get('/api/public/availability', {
    params: { branch: 'auckland', product: product.slug, quantity: 1, from, to },
  });
  expect(((await again.json()) as { band: string }).band).toBe('Available');
});

test('a customer pays the deposit from the order page, cancels online, and has it refunded', async ({
  page,
  request,
}) => {
  // The deposit job refunds within a minute of the cancel; the test waits for it.
  test.setTimeout(180_000);
  await page.clock.install({ time: start });
  const from = '2027-03-23T08:00';
  const to = '2027-03-25T16:00';
  const product = await bookableProduct(request, from, to);

  // Booked through the API, as the test above does; the deposit is left to pay from its page.
  const shop = page.request;
  const login = await shop.post(`${storefrontUrl}/api/shop/auth/login`, {
    data: { email: customer.email, password: password() },
  });
  expect(login.status()).toBe(200);
  const added = await shop.post(`${storefrontUrl}/api/shop/cart/lines`, {
    data: { product: product.slug, quantity: 1, branch: 'auckland', pickupAt: from, returnAt: to },
  });
  expect(added.status()).toBe(200);
  const cart = (await added.json()) as { version: string; price: { total: { amount: string } } };
  const placed = await shop.post(`${storefrontUrl}/api/shop/orders`, {
    data: { expectedTotal: cart.price.total.amount },
    headers: { 'If-Match': `"${cart.version}"`, 'Idempotency-Key': crypto.randomUUID() },
  });
  expect(placed.status()).toBe(201);
  const { number } = (await placed.json()) as { number: string };

  // The order's page asks for the deposit; the fake provider's test page takes it.
  await page.goto(`/account/orders/${number}`);
  const depositSection = page.getByRole('region', { name: 'Deposit' });
  const depositStatus = depositSection
    .getByText('Status', { exact: true })
    .locator('xpath=following-sibling::dd[1]');
  await expect(depositStatus).toHaveText('Waiting to be paid');
  await page.getByRole('button', { name: 'Pay the deposit' }).click();
  await expect(page).toHaveURL(/\/fake-checkout\/cs_fake_[0-9a-f]+$/);
  await page.getByRole('button', { name: /^Pay \$[\d,]+\.\d{2}$/ }).click();
  await expect(page).toHaveURL(new RegExp(`/account/orders/${number}\\?paid=1$`));
  await expect(depositStatus).toHaveText('Paid');

  // Cancel it: the email says the deposit goes back to the card.
  await page.getByRole('button', { name: 'Cancel this order' }).click();
  await page
    .getByRole('group', { name: new RegExp(`^Cancel order ${number}\\?`) })
    .getByRole('button', { name: 'Yes, cancel it' })
    .click();
  await expect(page.getByRole('status')).toHaveText(
    'Your order is cancelled. We have emailed you to say so.',
  );
  const email = await emailText(
    request,
    customer.email,
    `Your Mimic Hire booking ${number} is cancelled`,
  );
  expect(email).toMatch(
    /The deposit you paid, [\d.]+ NZD, is refunded to the card you paid with\./,
  );

  // The deposit job refunds it through the fake provider; the order's page then says so.
  await expect
    .poll(
      async () => {
        const answer = await shop.get(`${storefrontUrl}/api/shop/orders/${number}`);
        return ((await answer.json()) as { deposit: { status: string } }).deposit.status;
      },
      { timeout: 150_000, intervals: [2_000, 5_000] },
    )
    .toBe('Refunded');
  await page.reload();
  await expect(depositStatus).toHaveText('Refunded');
  await expectNoSeriousProblem(page, 'an order cancelled with its deposit refunded');
});

test('money goes back to the card an online deposit was paid with, and a debit note charges more', async ({
  page,
  request,
  browser,
}) => {
  test.setTimeout(120_000);
  await page.clock.install({ time: start });
  const from = '2027-03-02T14:00';
  const to = '2027-03-03T16:00';
  const product = await bookableProduct(request, from, to);

  // Booked through the API and the deposit paid on the fake provider's page, as above.
  const shop = page.request;
  const login = await shop.post(`${storefrontUrl}/api/shop/auth/login`, {
    data: { email: customer.email, password: password() },
  });
  expect(login.status()).toBe(200);
  const added = await shop.post(`${storefrontUrl}/api/shop/cart/lines`, {
    data: { product: product.slug, quantity: 1, branch: 'auckland', pickupAt: from, returnAt: to },
  });
  expect(added.status()).toBe(200);
  const cart = (await added.json()) as { version: string; price: { total: { amount: string } } };
  const placed = await shop.post(`${storefrontUrl}/api/shop/orders`, {
    data: { expectedTotal: cart.price.total.amount },
    headers: { 'If-Match': `"${cart.version}"`, 'Idempotency-Key': crypto.randomUUID() },
  });
  expect(placed.status()).toBe(201);
  const { number } = (await placed.json()) as { number: string };
  await page.goto(`/account/orders/${number}`);
  await page.getByRole('button', { name: 'Pay the deposit' }).click();
  await page.getByRole('button', { name: /^Pay \$[\d,]+\.\d{2}$/ }).click();
  await expect(page).toHaveURL(new RegExp(`/account/orders/${number}\\?paid=1$`));

  // The region's manager hires it out, takes it back, is paid the rest and closes the order.
  const staff = await browser.newContext({ baseURL: backOffice });
  const office = await staff.newPage();
  await office.clock.install({ time: start });
  await office.goto('/sign-in');
  await office.getByLabel('Email', { exact: true }).fill('north.manager@example.test');
  await office.getByLabel('Password', { exact: true }).fill(password());
  await office.getByRole('button', { name: 'Sign in' }).click();
  await expect(office.getByRole('heading', { name: /^Welcome, / })).toBeVisible();
  await office.goto('/orders?source=Online');
  await office.getByRole('link', { name: number, exact: true }).click();
  await expect(office).toHaveURL(/\/orders\/\d+$/);
  const orderPath = new URL(office.url()).pathname;

  const actions = office.getByRole('group', { name: 'Order actions' });
  await actions.getByRole('button', { name: 'Check out' }).click();
  const checkOut = office.getByRole('dialog');
  const unit = checkOut.getByRole('group', { name: /, allocated [A-Z]{3}-\d{4}$/ });
  const tag = (await unit.getAttribute('aria-label'))?.match(/[A-Z]{3}-\d{4}$/)?.[0] ?? '';
  await unit.getByLabel('Tag', { exact: true }).fill(tag);
  await checkOut.getByRole('button', { name: 'Check out' }).click();
  await closeNotice(office, `Order ${number} checked out.`);
  await actions.getByRole('button', { name: 'Check in' }).click();
  await office.getByRole('dialog').getByRole('button', { name: 'Check in' }).click();
  await closeNotice(office, `Order ${number} checked in.`);

  const money = office.getByRole('region', { name: 'Settlement' });
  await money.getByRole('button', { name: 'Take payment' }).click();
  await office.getByRole('dialog').getByRole('button', { name: 'Record payment' }).click();
  await closeNotice(office, `Payment recorded on order ${number}.`);
  await actions.getByRole('button', { name: 'Close' }).click();
  await office.getByRole('button', { name: 'Close and invoice' }).click();
  await closeNotice(office, `Order ${number} closed.`);

  // A credit note leaves the branch owing, and the money goes back to the card.
  const orderId = orderPath.split('/').pop();
  const notes = (await (
    await office.request.get(`/api/orders/${orderId}/credit-notes`)
  ).json()) as { version: string };
  const credited = await office.request.post(`/api/orders/${orderId}/credit-notes`, {
    data: { reason: 'A scratch was there before', lines: [{ kind: 'Hire', index: 0, amount: 10 }] },
    headers: { 'If-Match': `"${notes.version}"`, 'Idempotency-Key': crypto.randomUUID() },
  });
  expect(credited.status()).toBe(200);
  await office.reload();
  await money.getByRole('button', { name: 'Return to card' }).click();
  await office.getByRole('dialog').getByRole('button', { name: 'Return to card' }).click();
  await closeNotice(office, `Money returned to the card for order ${number}.`);
  await expect(money.getByText('Settled')).toBeVisible();

  // A debit note charges for something found later; the customer reads it on the storefront.
  await office.goto(`${orderPath}/invoice`);
  await office.getByRole('button', { name: 'Issue debit note' }).click();
  const debiting = office.getByRole('dialog');
  await debiting.getByLabel('What it is for').fill('A missing fuel cap');
  await debiting.getByLabel('Amount before tax').fill('20');
  await debiting.getByLabel('Reason').fill('Found after the return');
  await debiting.getByRole('button', { name: 'Issue debit note' }).click();
  await closeNotice(office, 'Debit note issued.');
  const noteNumber = (
    await office
      .getByRole('region', { name: 'Debit notes' })
      .getByRole('link', { name: /^[A-Z]+-DN-\d{6}$/ })
      .innerText()
  ).trim();
  await staff.close();

  await page.goto(`/account/orders/${number}`);
  await page.getByRole('link', { name: `Debit note ${noteNumber}` }).click();
  await expect(
    page.getByRole('heading', { level: 1, name: `Debit note ${noteNumber}` }),
  ).toBeVisible();
  await expect(page.getByText('A missing fuel cap')).toBeVisible();
});
