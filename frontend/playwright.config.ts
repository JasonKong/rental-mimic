import { defineConfig, devices } from '@playwright/test';

/**
 * End-to-end tests against the whole app as scripts/e2e.sh starts it: the image from
 * docker compose, on its own database, with the clock starting at Tuesday 2 March 2027, 9 am in
 * Auckland. The tests share that database, so they run one at a time.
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
