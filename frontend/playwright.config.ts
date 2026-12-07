import { defineConfig, devices } from '@playwright/test';

/**
 * End-to-end tests against the whole app as scripts/e2e.sh starts it: the app's image and the
 * storefront's from docker compose, on their own database, with the app's clock starting at
 * Tuesday 2 March 2027, 9 am in Auckland. The tests share that database, so they run one at a
 * time. The storefront's tests (storefront.e2e.ts) reach it at E2E_STOREFRONT_URL.
 */
export default defineConfig({
  testDir: 'e2e',
  testMatch: '*.e2e.ts',
  workers: 1,
  forbidOnly: !!process.env.CI,
  reporter: process.env.CI ? [['list'], ['html', { open: 'never' }]] : 'list',
  use: {
    baseURL: process.env.E2E_BASE_URL ?? 'http://localhost:8180',
    timezoneId: 'Pacific/Auckland',
    locale: 'en-NZ',
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
  },
  projects: [{ name: 'chromium', use: { ...devices['Desktop Chrome'] } }],
});
