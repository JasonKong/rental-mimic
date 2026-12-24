import { closeNotice, emailText, expect, password, storefrontUrl, test } from './fixtures';

/**
 * Settlement (M16): a unit comes back damaged, staff charge for it, take the payment, close the
 * order and read its invoice; the customer is emailed, and reads the same invoice on the
 * storefront. A region manager then credits the charge (M21) and gives the money back. The seeded account customer with a login is the customer.
 */
const customer = { email: 'accounts@totara-earthworks.example', name: 'Totara Earthworks' };
const pickup = '2027-03-02T10:00';
const returnAt = '2027-03-04T16:00';

test('a damaged return is charged, paid, closed and invoiced, then credited and refunded', async ({
  page,
  request,
  browser,
  signIn,
}) => {
  await signIn('akl.staff@example.test');

  // A quote for the customer, confirmed, checked out.
  await page.goto('/orders/new');
  await page.getByRole('combobox', { name: 'Customer' }).fill('Totara');
  await page.locator('.ant-select-item-option', { hasText: customer.name }).first().click();
  await page.getByRole('button', { name: 'Next' }).click();
  await page.getByLabel('Pickup', { exact: true }).fill(pickup);
  await page.getByLabel('Return', { exact: true }).fill(returnAt);
  await page.getByRole('button', { name: 'Next' }).click();
  await page.getByRole('combobox', { name: 'Add a product' }).fill('loader');
  await page.locator('.ant-select-item-option').first().click();
  await expect(page.getByText(/^[1-9]\d* of \d+ free$/)).toBeVisible();
  await page.getByRole('button', { name: 'Next' }).click();
  await page.getByRole('button', { name: 'Save as quote' }).click();
  const number =
    (await closeNotice(page, /Quote AKL01-\d{6} saved\./)).match(/AKL01-\d{6}/)?.[0] ?? '';
  const actions = page.getByRole('group', { name: 'Order actions' });
  const status = page
    .locator('.ant-tag')
    .filter({ hasText: /^(Quote|Reserved|On rent|Returned|Closed)$/ });
  await actions.getByRole('button', { name: 'Confirm' }).click();
  await closeNotice(page, `Order ${number} confirmed.`);
  await actions.getByRole('button', { name: 'Check out' }).click();
  const checkOut = page.getByRole('dialog');
  const unit = checkOut.getByRole('group', { name: /, allocated [A-Z]{3}-\d{4}$/ });
  const tag = (await unit.getAttribute('aria-label'))?.match(/[A-Z]{3}-\d{4}$/)?.[0] ?? '';
  await unit.getByLabel('Tag', { exact: true }).fill(tag);
  await checkOut.getByRole('button', { name: 'Check out' }).click();
  await closeNotice(page, `Order ${number} checked out.`);

  // Check in: the unit is damaged.
  await actions.getByRole('button', { name: 'Check in' }).click();
  const checkIn = page.getByRole('dialog');
  await checkIn.getByText('Damaged', { exact: true }).click();
  await checkIn.getByLabel('What is damaged').fill('Bent bucket teeth');
  await checkIn.getByRole('button', { name: 'Check in' }).click();
  await closeNotice(page, `Order ${number} checked in.`);
  await expect(status).toHaveText('Returned');

  // Settlement: the customer owes the hire; a damage charge adds to it.
  const money = page.getByRole('region', { name: 'Settlement' });
  await expect(money.getByText(/^The customer owes /)).toBeVisible();
  await money.getByRole('button', { name: 'Add charge' }).click();
  const charge = page.getByRole('dialog');
  await charge.getByLabel('What it is for').fill('Bent bucket teeth');
  await charge.getByLabel(/^Amount before tax/).fill('100');
  await charge.getByRole('button', { name: 'Add charge' }).click();
  await closeNotice(page, `Charge added to order ${number}.`);
  await expect(money.getByRole('row', { name: /Bent bucket teeth/ })).toContainText('115.00');

  // A close is refused until it is paid; paying leaves nothing owing.
  await actions.getByRole('button', { name: 'Close' }).click();
  const closing = page.getByRole('dialog');
  await expect(closing.getByText(/^The customer still owes /)).toBeVisible();
  await expect(closing.getByRole('button', { name: 'Write off and close' })).toBeDisabled();
  await closing.getByRole('button', { name: 'Not now' }).click();
  await money.getByRole('button', { name: 'Take payment' }).click();
  await page.getByRole('dialog').getByRole('button', { name: 'Record payment' }).click();
  await closeNotice(page, `Payment recorded on order ${number}.`);
  await expect(money.getByText('Settled')).toBeVisible();

  // Close: the invoice is issued, and on screen.
  await actions.getByRole('button', { name: 'Close' }).click();
  await page.getByRole('button', { name: 'Close and invoice' }).click();
  await closeNotice(page, `Order ${number} closed.`);
  await expect(status).toHaveText('Closed');
  const orderPath = new URL(page.url()).pathname;
  const invoiceLink = money.getByRole('link', { name: /^[A-Z]+-INV-\d{6}$/ });
  const invoiceNumber = (await invoiceLink.innerText()).trim();
  await invoiceLink.click();
  await expect(page.getByRole('heading', { name: `Invoice ${invoiceNumber}` })).toBeVisible();
  await expect(page.getByText('Bent bucket teeth')).toBeVisible();

  // The customer is emailed, and reads the same invoice on the storefront.
  const email = await emailText(
    request,
    customer.email,
    `Your Mimic Hire invoice ${invoiceNumber}`,
  );
  expect(email).toContain(`Your booking ${number} is closed.`);
  expect(email).toContain(`/account/orders/${number}/invoice`);
  const shop = await browser.newContext({ baseURL: storefrontUrl });
  const site = await shop.newPage();
  await site.goto('/account/sign-in');
  await site.getByLabel('Email', { exact: true }).fill(customer.email);
  await site.getByLabel('Password', { exact: true }).fill(password());
  await site.getByRole('button', { name: 'Sign in' }).click();
  await site.waitForURL((url) => !url.pathname.endsWith('/sign-in'));
  await site.goto(`/account/orders/${number}/invoice`);
  await expect(
    site.getByRole('heading', { level: 1, name: `Invoice ${invoiceNumber}` }),
  ).toBeVisible();
  await expect(site.getByText('Bent bucket teeth')).toBeVisible();

  // The region's manager takes the damage charge back with a credit note (M21).
  await page.getByRole('link', { name: 'Back to the order' }).click();
  await page.getByRole('button', { name: 'Sign out' }).click();
  await signIn('north.manager@example.test');
  await page.goto(`${orderPath}/invoice`);
  await page.getByRole('button', { name: 'Issue credit note' }).click();
  const crediting = page.getByRole('dialog');
  await crediting.getByLabel(/Bent bucket teeth/).fill('100');
  await crediting.getByLabel('Reason').fill('The damage was fair wear');
  await crediting.getByRole('button', { name: 'Issue credit note' }).click();
  await closeNotice(page, 'Credit note issued.');
  const noteLink = page
    .getByRole('region', { name: 'Credit notes' })
    .getByRole('link', { name: /^[A-Z]+-CN-\d{6}$/ });
  const noteNumber = (await noteLink.innerText()).trim();

  // The branch owes the money, gives it back, and nothing is left either way.
  await page.getByRole('link', { name: 'Back to the order' }).click();
  await expect(money.getByText('The branch owes the customer NZD 115.00')).toBeVisible();
  await money.getByRole('button', { name: 'Give refund' }).click();
  await page.getByRole('dialog').getByRole('button', { name: 'Record refund' }).click();
  await closeNotice(page, `Refund recorded on order ${number}.`);
  await expect(money.getByText('Settled')).toBeVisible();

  // The customer is emailed, and reads the credit note on the storefront.
  const creditEmail = await emailText(
    request,
    customer.email,
    `Your Mimic Hire credit note ${noteNumber}`,
  );
  expect(creditEmail).toContain('We owe you 115.00 NZD.');
  await site.goto(`/account/orders/${number}`);
  await site.getByRole('link', { name: `Credit note ${noteNumber}` }).click();
  await expect(
    site.getByRole('heading', { level: 1, name: `Credit note ${noteNumber}` }),
  ).toBeVisible();
  await expect(site.getByText('The damage was fair wear')).toBeVisible();
  await shop.close();
});
