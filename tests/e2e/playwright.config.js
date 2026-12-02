// @ts-check
// Browser tests for Ecordia Assess. Each test is named after its step in the written test scripts ("Ecordia Assess
// test scripts" Claude Doc), so "3.4" here is step 4 of Script 3 there.
//
// Run from this folder:  npm install (first time), then npm test; npm run report opens the last report.
// PORTAL_URL is the portal (default http://localhost:5290), API_URL the partner API (default http://localhost:5280):
// start both with start-dev.cmd. The tests sign in through emailed links read from dev-emails, pay with the simulated
// Stripe and use the practice partner's key, so they only work against a development copy.
const { defineConfig } = require('@playwright/test');

module.exports = defineConfig({
  testDir: './specs',
  workers: 1,             // one database, shared bookings
  fullyParallel: false,
  timeout: 90_000,
  expect: { timeout: 10_000 },
  retries: 0,
  reporter: [['list'], ['html', { open: 'never', outputFolder: 'report' }]],
  outputDir: 'results',
  use: {
    baseURL: process.env.PORTAL_URL || 'http://localhost:5290',
    locale: 'en-GB',
    timezoneId: 'Europe/London',
    screenshot: 'only-on-failure',
    trace: 'retain-on-failure',
    acceptDownloads: true,
  },
  projects: [
    { name: 'light', use: { colorScheme: 'light', viewport: { width: 1280, height: 900 } } },
    // Dark mode and the phone only need the screens looked at, not every journey run again.
    { name: 'dark', testMatch: /07-accessibility/, use: { colorScheme: 'dark', viewport: { width: 1280, height: 900 } } },
    { name: 'phone', testMatch: /07-accessibility/, use: { colorScheme: 'light', viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true } },
  ],
});
