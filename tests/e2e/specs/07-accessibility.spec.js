// @ts-check
// Script 7: WCAG 2.2 AA on the main screens for every role, in light and dark and on a phone (the dark and phone
// projects run this file only). axe checks contrast, names, labels and structure.
const { test, expect } = require('@playwright/test');
const AxeBuilder = require('@axe-core/playwright').default;
const { people, signIn } = require('../lib/assess');

async function check(page, url) {
  await page.goto(url);
  const r = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa']).analyze();
  const problems = r.violations.map(v => `${v.id}: ${v.nodes.slice(0, 3).map(n => n.target.join(' ')).join(' | ')}`);
  expect(problems, `${url}\n${problems.join('\n')}`).toEqual([]);
}

test('7.1 Public pages', async ({ page }) => {
  for (const url of ['/', '/SignIn', '/Join/Assessor', '/Join/Centre', '/Terms']) await check(page, url);
});

test('7.2 Assessor pages', async ({ page }) => {
  await signIn(page, people.assessor);
  for (const url of ['/Assessor', '/Assessor/Jobs?show=all', '/Assessor/Profile', '/Assessor/Skills', '/Assessor/Credentials', '/Assessor/Listing', '/Assessor/Payouts', '/Assessor/Reports', '/Assessor/Links', '/Assessor/Reviews'])
    await check(page, url);
  await page.goto('/Assessor/Jobs?show=all');
  const first = page.locator('table.data a').first();
  if (await first.count()) await check(page, await first.getAttribute('href') ?? '/Assessor');
});

test('7.3 Centre pages', async ({ page }) => {
  await signIn(page, people.centreAdmin);
  for (const url of ['/Centre', '/Centre/Search', '/Centre/Favourites', '/Centre/Search?fav=true', '/Centre/Bookings?show=all', '/Centre/Reports', '/Centre/Team', '/Centre/Settings']) await check(page, url);
  await page.goto('/Centre/Bookings?show=all');
  const first = page.locator('table.data a').first();
  if (await first.count()) await check(page, await first.getAttribute('href') ?? '/Centre');
  await page.goto('/Centre/Search');
  await check(page, await page.getByRole('link', { name: 'View profile' }).first().getAttribute('href') ?? '/Centre');
});

test("7.5 An IQA's reviews and review page", async ({ page }) => {
  await signIn(page, 'iqa@assess.test');
  await check(page, '/Assessor/Reviews');
  const href = await page.locator('table.data a').first().getAttribute('href').catch(() => null);
  if (href) await check(page, href);
});

test('7.7 Messaging pages (Script 11): inboxes, a conversation, enquiry, alerts, away, message reports', async ({ page }) => {
  await signIn(page, people.centreAdmin);
  for (const url of ['/Centre/Messages', '/Centre/Messages?show=unread', '/Alerts']) await check(page, url);
  await page.goto('/Centre/Messages');
  const thread = await page.locator('.inbox a').first().getAttribute('href').catch(() => null);
  if (thread) await check(page, thread);
  await page.goto('/Centre/Search');
  const ids = await page.locator('input[name="ids"]').evaluateAll(els => els.slice(0, 2).map(e => e.getAttribute('value')));
  await check(page, `/Centre/Enquiry?${ids.map(i => `ids=${i}`).join('&')}`);
  await signIn(page, people.assessor);
  for (const url of ['/Assessor/Messages', '/Assessor/Away', '/Alerts']) await check(page, url);
  await page.goto('/Assessor/Messages');
  const mine = await page.locator('.inbox a').first().getAttribute('href').catch(() => null);
  if (mine) await check(page, mine);
  await signIn(page, people.platform);
  for (const url of ['/Platform/MessageReports', '/Platform/MessageReports?closed=true']) await check(page, url);
});

test('7.4 Platform pages', async ({ page }) => {
  await signIn(page, people.platform);
  for (const url of ['/Platform', '/Platform/Prices', '/Platform/Discounts', '/Platform/Assessors', '/Platform/Centres', '/Platform/Problems', '/Platform/Disputes', '/Platform/Partners', '/Platform/Registers', '/Platform/Audit'])
    await check(page, url);
});

test('7.6 Development copy: practice people sign in in one click, the link shown on screen (and it passes axe)', async ({ page }) => {
  await page.goto('/SignIn');
  await expect(page.getByRole('heading', { name: 'Practice people (development copy only)' })).toBeVisible();
  await page.getByRole('button', { name: 'Jo Morgan, centre booker' }).click();
  await expect(page.getByText('no real email is sent')).toBeVisible();
  const r = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa']).analyze();
  expect(r.violations.map(v => v.id)).toEqual([]);
  await page.getByRole('link', { name: 'Open the sign-in link' }).click();
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page).toHaveURL(/\/Centre/);
});
