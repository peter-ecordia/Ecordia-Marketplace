// @ts-check
// Script 12: the new look sample in Ecordia's corporate colours (centre dashboard, search, a conversation). axe in
// light, dark and on a phone is in 07-accessibility (7.3 and 7.7 cover these pages).
const { test, expect } = require('@playwright/test');
const { people, signIn } = require('../lib/assess');

test('12.1 Dashboard: welcome band with the next step, number cards with icons that open their items, spend chart', async ({ page }) => {
  await signIn(page, people.centreAdmin);
  await page.goto('/Centre');
  const band = page.locator('.welcome');
  await expect(band).toContainText(/Good (morning|afternoon|evening), Sam/);
  await expect(band.getByRole('heading', { level: 1 })).toHaveText('Practice Training Centre');
  await expect(band.getByRole('link', { name: 'Find an assessor' })).toHaveAttribute('href', '/Centre/Search');
  // The header bar and welcome band are Ecordia midnight navy (#1b1f4e), as on www.ecordia.co.uk.
  expect(await page.locator('header.topbar').evaluate(e => getComputedStyle(e).backgroundColor)).toBe('rgb(27, 31, 78)');
  const cards = page.locator('a.card.stat');
  expect(await cards.count()).toBeGreaterThanOrEqual(7);
  for (const card of await cards.all()) {
    await expect(card.locator('svg.icon')).toHaveCount(1);
    expect(await card.getAttribute('href')).toMatch(/^\/Centre\//);
  }
  const need = page.locator('a.card.stat', { hasText: 'Need you' });
  const n = Number(await need.locator('.v').textContent());
  await expect(need).toHaveClass(n > 0 ? /hot/ : /^(?!.*hot)/);
  if (n > 0) await expect(band).toContainText(`${n} booking`);
  const chart = page.getByRole('img', { name: /Spend by month, last 12 months/ });
  await expect(chart).toBeVisible();
  await expect(chart.locator('rect.bar')).toHaveCount(12);
  await need.click();                                             // number cards open the items behind them
  await expect(page).toHaveURL(/\/Centre\/Bookings\?show=action/);
});

test('12.2 Search: assessor cards with an initials avatar, Verified and stars by the name, the main rate large', async ({ page }) => {
  await signIn(page, people.booker);
  await page.goto('/Centre/Search');
  await expect(page.getByRole('heading', { name: /assessors? found/ })).toBeVisible();
  const alex = page.locator('.profile-card', { hasText: 'Alex Rivers' });
  await expect(alex.locator('.avatar')).toHaveText('AR');
  await expect(alex.locator('.avatar')).toHaveAttribute('aria-hidden', 'true');
  await expect(alex.locator('.pc-meta')).toContainText('Verified');
  await expect(alex.locator('.pc-meta .stars')).toBeVisible();
  await expect(alex.locator('.pc-price')).toContainText('£35/hour');
  await expect(alex.locator('.pc-price')).toContainText('plus VAT');
  await expect(alex.locator('.pc-facts')).toContainText('jobs done');
  for (const b of ['View profile', 'Request a quote']) await expect(alex.getByRole('link', { name: b })).toBeVisible();
});

test('12.3 Conversation: chat bubbles, their avatar, day dividers, times, the send box; the tab names the other side', async ({ page }) => {
  await signIn(page, people.centreAdmin);
  await page.goto('/Centre/Messages');
  await page.locator('.inbox li', { hasText: 'Alex Rivers' }).filter({ hasText: 'General' }).first().locator('a').click();
  await expect(page).toHaveTitle('Messages with Alex Rivers · Ecordia Assess');
  await expect(page.locator('.chat-head .avatar')).toHaveText('AR');
  await expect(page.locator('#thread li.day').first()).toHaveText(/Today|Yesterday|day|\d/);
  await expect(page.locator('.msg.theirs').first().locator('.avatar')).toHaveText('AR');
  await expect(page.locator('.msg.mine .avatar')).toHaveCount(0);
  await expect(page.locator('.msg.theirs .msg-head .small').first()).toHaveText(/^\d\d:\d\d$/);
  await expect(page.getByLabel(/Your message/)).toBeVisible();
  await page.locator('.send-box summary', { hasText: 'Attach files' }).click();
  await expect(page.getByLabel('Attach files (optional)')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Send' })).toBeVisible();
});

test('12.4 Phone: the welcome band, cards and bubbles fit the screen with no sideways scrolling', async ({ page }) => {
  await page.setViewportSize({ width: 375, height: 812 });
  await signIn(page, people.centreAdmin);
  for (const url of ['/Centre', '/Centre/Search']) {
    await page.goto(url);
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
  }
  await page.goto('/Centre/Messages');
  await page.locator('.inbox a').first().click();
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
});
