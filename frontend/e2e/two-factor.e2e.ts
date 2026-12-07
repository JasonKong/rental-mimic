import { expect, password, test } from './fixtures';
import { totp } from './totp';

/** The seeded shift lead and the authenticator key the seed gives them (SeedData.cs). */
const shiftLead = { email: 'akl.lead@example.test', key: 'SFW7NTZFHB5ITCQFLDQYNONHDX5BTK5D' };

test('the shift lead signs in with a code from the app', async ({ page }) => {
  await page.goto('/sign-in');
  await page.getByLabel('Email', { exact: true }).fill(shiftLead.email);
  await page.getByLabel('Password', { exact: true }).fill(password());
  await page.getByRole('button', { name: 'Sign in' }).click();

  const code = page.getByLabel('Code', { exact: true });
  await expect(code).toBeVisible();
  await code.fill(totp(shiftLead.key));
  await page.getByRole('button', { name: 'Continue' }).click();

  await expect(page.getByRole('heading', { name: 'Welcome, Kiri Auckland' })).toBeVisible();
  await page.getByRole('link', { name: 'Your account' }).click();
  await expect(page.getByText(/^On\. You have \d+ unused recovery codes?\.$/)).toBeVisible();
});

test('a staff member who has left cannot sign in', async ({ page }) => {
  await page.goto('/sign-in');
  await page.getByLabel('Email', { exact: true }).fill('akl.former@example.test');
  await page.getByLabel('Password', { exact: true }).fill(password());
  await page.getByRole('button', { name: 'Sign in' }).click();

  await expect(page.getByRole('alert')).toContainText('The email or password is not right.');
  await expect(page.getByLabel('Code', { exact: true })).toHaveCount(0);
  await expect(page.getByRole('heading', { name: /^Welcome, / })).toHaveCount(0);
});
