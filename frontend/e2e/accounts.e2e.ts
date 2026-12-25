import type { APIRequestContext, Page } from '@playwright/test';
import { emailText, expect, password, storefrontTest as test, storefrontUrl } from './fixtures';
import { totp } from './totp';

/**
 * Customer accounts on the storefront (M12), with the emails read from Mailpit's API: compose
 * starts Mailpit with the app. Mailpit keeps the emails of earlier runs, so each run registers a new
 * address.
 */
const backOffice = process.env.E2E_BASE_URL ?? 'http://localhost:8180';

/** The made-up account customer with a discount, whose confirmed login the seed adds. */
const seeded = { email: 'accounts@totara-earthworks.example', name: 'Totara Earthworks Ltd' };

test.use({ baseURL: storefrontUrl });

/** The storefront link in the newest email to `to` with this subject. */
async function linkInEmail(
  request: APIRequestContext,
  to: string,
  subject: string,
): Promise<string> {
  const link = /^https?:\/\/\S+\/account\/\S+$/m.exec(await emailText(request, to, subject))?.[0];
  if (link === undefined) {
    throw new Error(`The email "${subject}" to ${to} has no link.`);
  }

  return link;
}

async function signIn(page: Page, email: string, secret: string) {
  await page.goto('/account/sign-in');
  await page.getByLabel('Email', { exact: true }).fill(email);
  await page.getByLabel('Password', { exact: true }).fill(secret);
  await page.getByRole('button', { name: 'Sign in' }).click();
}

test('a visitor opens an account, confirms it from the email, and resets a forgotten password', async ({
  page,
  request,
}) => {
  const email = `visitor-${Date.now()}@example.test`;
  const first = 'First-password-2027';
  const second = 'Second-password-2027';

  await page.goto('/account/register');
  await page.getByLabel('Name', { exact: true }).fill('Rua Visitor');
  await page.getByLabel('Email', { exact: true }).fill(email);
  await page.getByLabel('Password', { exact: true }).fill(first);
  await page.getByRole('button', { name: 'Open an account' }).click();
  await expect(
    page.getByText(`Check your email. We have sent a message to ${email}`),
  ).toBeVisible();

  await page.goto(await linkInEmail(request, email, 'Confirm your email for Mimic Hire'));
  await page.getByRole('button', { name: 'Confirm my email' }).click();
  await expect(page.getByText('Your email is confirmed.')).toBeVisible();
  await expect(page).toHaveURL(/\/account\?confirmed=1$/);
  await expect(page.getByRole('link', { name: 'Your account: Rua Visitor' })).toBeVisible();

  await page.getByRole('button', { name: 'Sign out' }).click();
  await expect(page.getByRole('link', { name: 'Sign in' })).toBeVisible();
  await signIn(page, email, first);
  await expect(page.getByRole('heading', { name: 'Your account', exact: true })).toBeVisible();
  await expect(page.getByLabel('Name', { exact: true })).toHaveValue('Rua Visitor');
  await page.getByRole('button', { name: 'Sign out' }).click();
  await expect(page.getByRole('link', { name: 'Sign in' })).toBeVisible();

  await page.goto('/account/forgot');
  await page.getByLabel('Email', { exact: true }).fill(email);
  await page.getByRole('button', { name: 'Send me a link' }).click();
  await expect(page.getByText(`If ${email} has an account, we have sent it a link`)).toBeVisible();

  await page.goto(await linkInEmail(request, email, 'Reset your Mimic Hire password'));
  await page.getByLabel('New password', { exact: true }).fill(second);
  await page.getByRole('button', { name: 'Set my new password' }).click();
  await expect(page.getByText('Your password is changed')).toBeVisible();

  await signIn(page, email, first);
  await expect(page.getByText('The email or password is not right.')).toBeVisible();
  await signIn(page, email, second);
  await expect(page.getByRole('heading', { name: 'Your account', exact: true })).toBeVisible();
});

test('the seeded customer signs in to its account', async ({ page }) => {
  await signIn(page, seeded.email, password());

  await expect(page.getByRole('heading', { name: 'Your account', exact: true })).toBeVisible();
  await expect(page.getByLabel('Name', { exact: true })).toHaveValue(seeded.name);
  await expect(page.getByRole('link', { name: `Your account: ${seeded.name}` })).toBeVisible();
});

test("a customer's cookie opens nothing of the back office, and a staff cookie nothing of the account", async ({
  playwright,
}) => {
  const customer = await playwright.request.newContext({ baseURL: backOffice });
  const staff = await playwright.request.newContext({ baseURL: backOffice });
  try {
    const login = { data: { email: seeded.email, password: password() } };
    expect((await customer.post('/api/shop/auth/login', login)).status()).toBe(200);
    expect((await customer.get('/api/shop/me')).status()).toBe(200);
    expect((await customer.get('/api/customers')).status()).toBe(401);
    expect((await customer.get('/api/auth/me')).status()).toBe(401);

    const admin = { data: { email: 'admin@example.test', password: password() } };
    expect((await staff.post('/api/auth/login', admin)).status()).toBe(200);
    expect((await staff.get('/api/customers')).status()).toBe(200);
    expect((await staff.get('/api/shop/me')).status()).toBe(401);
  } finally {
    await customer.dispose();
    await staff.dispose();
  }
});

test('a customer turns on two-factor sign-in and then signs in with a code', async ({ page }) => {
  const email = `two-factor-${Date.now()}@example.test`;
  const secret = 'First-password-2027';

  // An account need not be confirmed to protect its sign-in.
  await page.goto('/account/register');
  await page.getByLabel('Name', { exact: true }).fill('Tui Careful');
  await page.getByLabel('Email', { exact: true }).fill(email);
  await page.getByLabel('Password', { exact: true }).fill(secret);
  await page.getByRole('button', { name: 'Open an account' }).click();
  await expect(page.getByText('Check your email.')).toBeVisible();
  await signIn(page, email, secret);
  await page.getByRole('button', { name: 'Turn on two-factor sign-in' }).click();
  const key = await page.locator('code').innerText();
  await page.getByLabel('Code from your authenticator app').fill(totp(key));
  await page.getByRole('button', { name: 'Turn it on' }).click();
  await expect(
    page.getByRole('list', { name: 'Recovery codes' }).getByRole('listitem'),
  ).toHaveCount(10);

  await page.getByRole('button', { name: 'Sign out' }).click();
  await signIn(page, email, secret);
  await page.getByLabel('Code from your authenticator app').fill(totp(key));
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByRole('heading', { name: 'Your account', exact: true })).toBeVisible();
});
