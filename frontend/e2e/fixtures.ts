import { test as base, expect, type APIRequestContext, type Page } from '@playwright/test';

/** When the e2e container's clock starts (compose.e2e.yaml); the browser's starts there too. */
export const start = new Date('2027-03-02T09:00:00+13:00');

/** Every seeded user's password, from compose.yaml; scripts/e2e.sh passes it on. */
export function password(): string {
  const value = process.env.E2E_PASSWORD;
  if (!value) {
    throw new Error(
      'Set E2E_PASSWORD to the seeded users’ password (Seed__Password in compose.yaml).',
    );
  }

  return value;
}

/**
 * The page runs on the test clock and fails the test if the content security policy blocks
 * anything. `signIn` signs in through the sign-in page.
 */
export const test = base.extend<{ signIn: (email: string) => Promise<void> }>({
  page: async ({ page }, use) => {
    const blocked: string[] = [];
    page.on('console', (message) => {
      if (message.type() === 'error' && message.text().includes('Content Security Policy')) {
        blocked.push(message.text());
      }
    });
    await page.clock.install({ time: start });
    await use(page);
    expect(blocked, 'Nothing is blocked by the content security policy').toEqual([]);
  },
  signIn: async ({ page }, use) => {
    await use(async (email) => {
      await page.goto('/sign-in');
      await page.getByLabel('Email', { exact: true }).fill(email);
      await page.getByLabel('Password', { exact: true }).fill(password());
      await page.getByRole('button', { name: 'Sign in' }).click();
      await expect(page.getByRole('heading', { name: /^Welcome, / })).toBeVisible();
    });
  },
});

/** The storefront's image, which scripts/e2e.sh starts beside the app. */
export const storefrontUrl = process.env.E2E_STOREFRONT_URL ?? 'http://localhost:8280';

/**
 * The storefront's pages, with the same check as the back office's: nothing may be blocked by the
 * content security policy. The browser keeps its own clock: the storefront shows nothing that
 * depends on the browser's day.
 */
export const storefrontTest = base.extend({
  page: async ({ page }, use) => {
    const blocked: string[] = [];
    page.on('console', (message) => {
      if (message.type() === 'error' && message.text().includes('Content Security Policy')) {
        blocked.push(message.text());
      }
    });
    await use(page);
    expect(blocked, 'Nothing is blocked by the content security policy').toEqual([]);
  },
});

/** Signs the API context in as `email`; its later requests carry the session cookie. */
export async function signInApi(request: APIRequestContext, email: string) {
  const response = await request.post('/api/auth/login', { data: { email, password: password() } });
  expect(response.status()).toBe(200);
}

/**
 * Checks that a notification says this and closes it, as a user would: the notifications stack
 * over the page's buttons, and stay while the pointer is on them.
 */
export async function closeNotice(page: Page, text: string | RegExp): Promise<string> {
  const notice = page.getByRole('alert').filter({ hasText: text });
  await expect(notice).toBeVisible();
  const said = await notice.innerText();
  await notice.getByRole('button', { name: 'Close' }).click();
  await expect(notice).toBeHidden();
  return said;
}

/** Mailpit, which compose starts with the app: the app sends its emails there (M12). */
export const mailpitUrl = process.env.E2E_MAILPIT_URL ?? 'http://localhost:8025';

/**
 * The text of the newest email to `to` with this subject, read from Mailpit's API. The app sends
 * from its outbox every few seconds, so this waits for the email to arrive.
 */
export async function emailText(
  request: APIRequestContext,
  to: string,
  subject: string,
): Promise<string> {
  let text: string | undefined;
  await expect
    .poll(
      async () => {
        const search = await request.get(`${mailpitUrl}/api/v1/search`, {
          params: { query: `to:${to}` },
        });
        const { messages } = (await search.json()) as {
          messages: { ID: string; Subject: string }[];
        };
        const message = messages.find((m) => m.Subject === subject);
        if (message === undefined) {
          return undefined;
        }

        const body = (await (
          await request.get(`${mailpitUrl}/api/v1/message/${message.ID}`)
        ).json()) as { Text: string };
        text = body.Text;
        return text;
      },
      { message: `The email "${subject}" to ${to}`, timeout: 30_000 },
    )
    .toBeDefined();
  if (text === undefined) {
    throw new Error('No email.');
  }

  return text;
}

export { expect };
