// @ts-check
// Script 10: favourite assessors (DB 005). A centre marks assessors as favourites so it can find them quickly. The
// list belongs to the centre (its whole team sees it), only that centre can see it, and the assessor isn't told.
const { test, expect } = require('@playwright/test');
const { people, signIn, api, run } = require('../lib/assess');

test.describe.configure({ mode: 'serial' });

test('10.1 Practice data: the practice centre starts with Alex Rivers as a favourite, on the dashboard and its own page', async ({ page }) => {
  await signIn(page, people.centreAdmin);
  await page.goto('/Centre');
  const card = page.locator('a.card', { hasText: 'Favourite assessors' });
  await expect(card).toBeVisible();
  await card.click();   // number cards open the items behind them
  await expect(page).toHaveURL(/\/Centre\/Favourites/);
  const alex = page.locator('.profile-card', { hasText: 'Alex Rivers' });
  await expect(alex).toContainText('Favourite');
  await expect(alex).toContainText(/Added by (Sam Patel|your team)/);
  await expect(alex.getByRole('link', { name: 'Request a quote' })).toBeVisible();
});

test('10.2 A booker adds a favourite from search: the page stays on the same card, the notice links to the list', async ({ page }) => {
  await signIn(page, people.booker);
  await page.goto('/Centre/Search?q=Chris');
  const chris = page.locator('.profile-card', { hasText: 'Chris Okafor' });
  await chris.getByRole('button', { name: 'Add to favourites' }).click();
  await expect(page.locator('.flash.ok')).toContainText('Chris Okafor is in your favourites.');
  await expect(page).toHaveURL(/\/Centre\/Search\?q=Chris#a-/);   // same search, same card
  await expect(page.locator('.flash.ok').getByRole('link', { name: 'See your favourites' })).toBeVisible();
  await expect(page.locator('.profile-card', { hasText: 'Chris Okafor' })).toContainText('Favourite');
  await expect(page.locator('.profile-card', { hasText: 'Chris Okafor' }).getByRole('button', { name: 'Remove from favourites' })).toBeVisible();

  // The whole team shares the list: the centre's admin sees who added it.
  await signIn(page, people.centreAdmin);
  await page.goto('/Centre/Favourites');
  await expect(page.locator('.profile-card', { hasText: 'Chris Okafor' })).toContainText(/Added by (Jo Morgan|your team)/);
});

test('10.3 "Favourites only" narrows search to the centre\'s favourites', async ({ page }) => {
  await signIn(page, people.booker);
  await page.goto('/Centre/Search');
  await page.getByLabel('Favourites only').check();
  await page.getByRole('button', { name: 'Search' }).click();
  await expect(page).toHaveURL(/fav=true/);
  const cards = page.locator('.profile-card');
  await expect(cards.filter({ hasText: 'Alex Rivers' })).toHaveCount(1);
  await expect(cards.filter({ hasText: 'Chris Okafor' })).toHaveCount(1);
  for (const c of await cards.all()) await expect(c).toContainText('Favourite');   // nobody else
});

test('10.4 Adding or removing from the profile page; removing keeps the place and says so', async ({ page }) => {
  await signIn(page, people.booker);
  await page.goto('/Centre/Search?q=Chris');
  await page.locator('.profile-card', { hasText: 'Chris Okafor' }).getByRole('link', { name: 'View profile' }).click();
  const profile = page.url();
  await page.getByRole('button', { name: 'Remove from favourites' }).click();
  await expect(page.locator('.flash.ok')).toContainText('Chris Okafor is no longer one of your favourites.');
  expect(page.url().split('#')[0]).toBe(profile);
  await page.getByRole('button', { name: 'Add to favourites' }).click();
  await expect(page.locator('.flash.ok')).toContainText('Chris Okafor is in your favourites.');
});

test('10.5 Partner API: list, add and remove favourites; search marks them and can list only them', async () => {
  const search = await api('GET', '/v1/assessors?q=Chris');
  expect(search.status).toBe(200);
  const chris = search.json.find(a => a.name === 'Chris Okafor');
  expect(chris.favourite).toBe(true);

  const list = await api('GET', '/v1/centre/favourites');
  expect(list.status).toBe(200);
  expect(list.json.map(f => f.assessor.name)).toEqual(expect.arrayContaining(['Alex Rivers', 'Chris Okafor']));

  expect((await api('DELETE', `/v1/centre/favourites/${chris.id}?by=E2E`)).status).toBe(204);
  expect((await api('DELETE', `/v1/centre/favourites/${chris.id}?by=E2E`)).status).toBe(204);   // twice is fine
  const only = await api('GET', '/v1/assessors?favourites=true');
  expect(only.json.map(a => a.name)).not.toContain('Chris Okafor');
  expect(only.json.every(a => a.favourite === true)).toBe(true);

  expect((await api('PUT', `/v1/centre/favourites/${chris.id}?by=E2E`)).status).toBe(204);
  expect((await api('GET', '/v1/centre/favourites')).json.map(f => f.assessor.name)).toContain('Chris Okafor');
  // Without naming a centre, search says nothing about favourites, and favourites=true is refused.
  expect((await api('GET', '/v1/assessors?q=Chris', undefined, { centre: null })).json[0].favourite ?? null).toBeNull();
  expect((await api('GET', '/v1/assessors?favourites=true', undefined, { centre: null })).status).toBeGreaterThanOrEqual(400);
  // Tidy up so the practice data stays as it started.
  expect((await api('DELETE', `/v1/centre/favourites/${chris.id}`)).status).toBe(204);
});

test('10.6 Must NOT: another centre doesn\'t see this centre\'s favourites', async ({ page }) => {
  const id = run();
  const email = `e2e.favcentre.${id}@example.test`;
  await page.goto('/Join/Centre');
  await page.getByLabel('Your first name').fill('Robin');
  await page.getByLabel('Your last name').fill('Other');
  await page.getByLabel('Your work email').fill(email);
  await page.getByLabel('Centre name').fill(`E2E Other Centre ${id}`);
  await page.getByLabel(/I accept the marketplace terms/).check();
  await page.getByRole('button', { name: 'Sign up' }).click();
  await expect(page.getByText('Check your email')).toBeVisible();
  await signIn(page, email);
  await page.goto('/Centre/Favourites');
  await expect(page.getByText('No favourites yet.')).toBeVisible();
  await page.goto('/Centre/Search?q=Alex');
  const alex = page.locator('.profile-card', { hasText: 'Alex Rivers' });
  await expect(alex).not.toContainText('Favourite');
  await expect(alex.getByRole('button', { name: 'Add to favourites' })).toBeVisible();
});

test('10.7 Must NOT: assessors and the platform team have no favourites page; assessors aren\'t told', async ({ page }) => {
  await signIn(page, people.assessor);
  await page.goto('/Centre/Favourites');
  await expect(page.getByRole('heading', { name: 'Favourite assessors' })).toHaveCount(0);
  await page.goto('/Assessor');
  await expect(page.getByText(/favourite/i)).toHaveCount(0);

  await signIn(page, people.platform);
  await page.goto('/Centre/Favourites');
  await expect(page.getByRole('heading', { name: 'Favourite assessors' })).toHaveCount(0);
});

test('10.8 A favourite who stops taking bookings stays on the list, without Request a quote; Can\'t find a button? says why', async ({ page }) => {
  await signIn(page, people.assessor);
  await page.goto('/Assessor/Profile');
  await page.getByRole('button', { name: 'Hide me from search for now' }).click();
  await expect(page.getByText('You\'re hidden from search.')).toBeVisible();
  try {
    await signIn(page, people.booker);
    await page.goto('/Centre/Favourites');
    const alex = page.locator('.profile-card', { hasText: 'Alex Rivers' });
    await expect(alex).toContainText('Not taking bookings at the moment');
    await expect(alex.getByRole('link', { name: 'Request a quote' })).toHaveCount(0);
    await page.getByText('Can\'t find a button?').click();
    await expect(page.getByText(/Request a quote isn't shown for a favourite who isn't taking bookings/)).toBeVisible();
  } finally {
    await signIn(page, people.assessor);
    await page.goto('/Assessor/Profile');
    await page.getByRole('button', { name: 'Show me in search again' }).click();
    await expect(page.getByText('You\'re shown in search again.')).toBeVisible();
  }
});
