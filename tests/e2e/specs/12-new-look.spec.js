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
  // At most 50 cards; when more match, the heading and a note say so rather than calling 50 the whole list.
  expect(await page.locator('.profile-card').count()).toBeLessThanOrEqual(50);
  if (/^More than 50/.test(await page.getByRole('heading', { name: /assessors? found/ }).innerText()))
    await expect(page.getByText('Showing the first 50, in the order you chose.')).toBeVisible();
  else expect(await page.locator('.profile-card').count()).toBeLessThan(51);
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
  // The send box isn't fixed to the screen, so it never covers messages or their Report and Edit buttons (WCAG 2.4.11).
  expect(await page.locator('.send-box').evaluate(e => getComputedStyle(e).position)).toBe('static');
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

// Rolled out to every page (Peter, 2 Dec 2026). Screenshots go to tests/e2e/screenshots/new-look (not kept in git) for a look by eye.
const shot = (page, name) => page.screenshot({ path: `screenshots/new-look/${name}.png`, fullPage: true });

test('12.5 Assessor dashboard: welcome band, icon number cards that open their items, earnings chart; the get-ready checklist shows progress', async ({ page }) => {
  await signIn(page, people.assessor);
  await page.goto('/Assessor');
  const band = page.locator('.welcome');
  await expect(band.getByRole('heading', { level: 1 })).toHaveText('Hello, Alex');
  await expect(band).toContainText('Shown to centres');
  const cards = page.locator('a.card.stat');
  await expect(cards).toHaveCount(7);
  for (const card of await cards.all()) await expect(card.locator('svg.icon')).toHaveCount(1);
  await expect(page.getByRole('img', { name: /Paid to you by month, last 12 months/ }).locator('rect.bar')).toHaveCount(12);
  await shot(page, 'assessor-dashboard');
  await page.locator('a.card.stat', { hasText: 'Requests to answer' }).click();
  await expect(page).toHaveURL(/\/Assessor\/Jobs\?show=requests/);
  await signIn(page, people.assessor2);   // Priya isn't set up: the checklist shows how far she's got
  await page.goto('/Assessor');
  await expect(page.getByRole('heading', { name: 'Get ready to take bookings' })).toBeVisible();
  await expect(page.getByRole('img', { name: /of \d steps done/ })).toBeVisible();
  await expect(page.locator('.welcome')).toContainText(/Hello, Priya/);
});

test('12.6 Platform dashboard: welcome band with what needs attention, nine icon cards, booking fees chart', async ({ page }) => {
  await signIn(page, people.platform);
  await page.goto('/Platform');
  await expect(page.locator('.welcome').getByRole('heading', { level: 1 })).toHaveText('Ecordia Assess platform');
  await expect(page.locator('.welcome')).toContainText(/problem report|No open problem reports/);
  await expect(page.locator('a.card.stat')).toHaveCount(9);
  await expect(page.getByRole('img', { name: /Booking fees by month, last 12 months/ }).locator('rect.bar')).toHaveCount(12);
  await shot(page, 'platform-dashboard');
  await page.locator('a.card.stat', { hasText: 'Open problem reports' }).click();
  await expect(page).toHaveURL(/\/Platform\/Problems/);
});

test('12.7 Bookings: avatars in the list, a progress stepper on the booking, and the Messages button reads "Messages"', async ({ page }) => {
  await signIn(page, people.centreAdmin);
  await page.goto('/Centre/Bookings?show=active');
  const row = page.locator('table.data tbody tr').first();
  await expect(row.locator('.who-cell .avatar')).toHaveCount(1);
  await shot(page, 'bookings-list');
  await row.locator('a').first().click();
  const steps = page.getByRole('list', { name: 'Progress' });
  await expect(steps.locator('li')).toHaveCount(6);
  await expect(steps.locator('li[aria-current="step"]')).toHaveCount(1);
  await expect(steps.locator('li.done').first()).toHaveText('Requested');
  const messages = page.locator('.head').getByRole('link', { name: /^Messages/ });
  if (await messages.count()) await expect(messages).not.toContainText('@if');   // Razor once printed "Messages@if (…)"
  await shot(page, 'booking');
});

test('12.8 Inbox rows have the other side\'s avatar; the public home page has the navy hero and icon lists', async ({ page, browser }) => {
  await signIn(page, people.centreAdmin);
  await page.goto('/Centre/Messages');
  await expect(page.locator('.inbox li').first().locator('.avatar')).toHaveCount(1);
  await shot(page, 'inbox');
  const ctx = await browser.newContext({ baseURL: new URL(page.url()).origin });   // signed out
  const home = await ctx.newPage();
  await home.goto('/');
  expect(await home.locator('.hero').evaluate(e => getComputedStyle(e).backgroundImage)).toContain('linear-gradient');
  await expect(home.locator('.feature-list li')).toHaveCount(8);
  await shot(home, 'home');
  await ctx.close();
});
