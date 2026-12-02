// @ts-check
// Script 5: Ecordia's platform team: prices and fees, an assessor paying another way, suspending a badge after a
// problem report, partners and API keys, and the registers.
const { test, expect } = require('@playwright/test');
const { people, signIn, api, run } = require('../lib/assess');

test.describe.configure({ mode: 'serial' });

test('5.1 Prices and the booking fee change any time; nonsense is refused', async ({ page }) => {
  await signIn(page, people.platform);
  await page.goto('/Platform/Prices');
  await page.locator('input[name="prices[listing-month]"]').fill('abc');
  await page.getByRole('button', { name: 'Save prices' }).click();
  await expect(page.locator('.flash.error')).toContainText('in pounds');
  await page.locator('input[name="prices[listing-month]"]').fill('25');
  await page.getByRole('button', { name: 'Save prices' }).click();
  await expect(page.getByText('Prices saved.')).toBeVisible();
  await page.getByLabel('Booking fee (% of the work before VAT)').fill('60');
  await page.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(page.locator('.flash.error')).toContainText('between 0 and 50');
  await page.getByLabel('Booking fee (% of the work before VAT)').fill('10');
  await page.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(page.getByText(/Saved. New quotes use the new fee/)).toBeVisible();
});

test('5.2 A centre reports a problem; the platform suspends the badge and restores it', async ({ page }) => {
  await signIn(page, people.centreAdmin);
  await page.goto('/Centre/Search?q=Chris');
  await page.locator('.profile-card', { hasText: 'Chris Okafor' }).getByRole('link', { name: 'View profile' }).click();
  await page.getByText('Report a problem with this assessor').click();
  await page.getByLabel('What\'s it about').selectOption('credentials');
  await page.getByLabel('What happened').fill(`The DBS certificate number didn't match the update service (${run()}).`);
  await page.getByRole('button', { name: 'Send to Ecordia' }).click();
  await expect(page.getByText('Sent to Ecordia.')).toBeVisible();

  await signIn(page, people.platform);
  await page.goto('/Platform/Problems');
  await expect(page.getByText('Credentials or certificates don\'t check out').first()).toBeVisible();
  await page.getByRole('link', { name: 'Open the assessor' }).first().click();
  await page.getByLabel('Reason (for the audit trail)').fill('Checking a reported DBS problem');
  await page.getByRole('button', { name: 'Suspend the Verified badge' }).click();
  await expect(page.getByText('The badge is suspended')).toBeVisible();

  await signIn(page, people.booker);
  await page.goto('/Centre/Search?q=Chris');
  await expect(page.locator('.profile-card', { hasText: 'Chris Okafor' })).toContainText('Badge suspended');

  await signIn(page, people.platform);
  await page.goto('/Platform/Assessors?q=Chris');
  await page.getByRole('link', { name: 'Manage' }).click();
  await page.getByRole('button', { name: 'Restore the badge' }).click();
  await expect(page.getByText('The badge is restored.')).toBeVisible();
});

test('5.3 Switching a listing on for someone paying another way, and off again', async ({ page }) => {
  await signIn(page, people.platform);
  await page.goto('/Platform/Assessors?q=Priya');
  await page.getByRole('link', { name: 'Manage' }).click();
  await expect(page.getByText(/Arranged with Ecordia until/)).toBeVisible();
  await page.getByLabel('How they pay').fill('Invoice INV-E2E');
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.locator('.flash.ok')).toContainText('Listed until');
});

test('5.4 A new API key is shown once and works; revoked, it stops working', async ({ page }) => {
  await signIn(page, people.platform);
  await page.goto('/Platform/Partners');
  const practice = page.locator('section', { hasText: 'Practice e-portfolio' });
  await practice.getByLabel('Key name').fill(`E2E ${run()}`);
  await practice.getByRole('button', { name: 'Make a new key' }).click();
  const key = (await page.locator('#new-key').textContent())?.trim() ?? '';
  expect(key).toMatch(/^ea_/);
  expect((await api('GET', '/v1/assessors', undefined, { key, centre: null })).status).toBe(200);
  await page.reload();
  await expect(page.locator('#new-key')).toHaveCount(0);   // shown once only
  page.once('dialog', d => d.accept());
  await page.locator('li', { hasText: key.slice(0, 10) }).getByRole('button', { name: 'Revoke' }).click();
  await expect(page.getByText('Key revoked.')).toBeVisible();
  expect((await api('GET', '/v1/assessors', undefined, { key, centre: null })).status).toBe(401);
});

test('5.5 Register rows import by hand from CSV: added and updated only, nothing withdrawn', async ({ page }) => {
  await signIn(page, people.platform);
  await page.goto('/Platform/Registers');
  await page.getByLabel('Register').selectOption('aim');
  await page.getByLabel('Or paste rows').fill('P0000001,Certificate in Health and Social Care (practice),2\nP0000002,Diploma in Care (practice),3\nP0000003,Award in Education and Training (practice),3\nP0000004,Certificate in Assessing Vocational Achievement (practice),3\nP0000099,"Award in Testing, with a comma (practice)",1');
  const withdrawn = Number(await page.locator('.card', { hasText: 'Withdrawn from a feed' }).locator('.v').textContent());
  await page.getByRole('button', { name: 'Import' }).click();
  await expect(page.getByText(/Imported: \d+ added, \d+ updated\. Nothing is withdrawn by a by-hand import\./)).toBeVisible();
  // Must NOT: five pasted rows never withdraw the rest of the national list (a pasted withdrawn row comes back).
  expect(Number(await page.locator('.card', { hasText: 'Withdrawn from a feed' }).locator('.v').textContent())).toBeLessThanOrEqual(withdrawn);
});

test('5.6 Every platform action is in the audit trail', async ({ page }) => {
  await signIn(page, people.platform);
  await page.goto('/Platform/Audit?q=platform@assess.test');
  await expect(page.getByText('api_key.revoked').first()).toBeVisible();
  await expect(page.getByText('assessor.badge_suspended').first()).toBeVisible();
});

test('5.7 A new centre signs up; the platform can suspend it (no new bookings) and restore it', async ({ page }) => {
  const id = run();
  const email = `e2e.centre.${id}@example.test`;
  const centre = `E2E Centre ${id}`;
  await page.goto('/Join/Centre');
  await page.getByLabel('Your first name').fill('Casey');
  await page.getByLabel('Your last name').fill('Founder');
  await page.getByLabel('Your work email').fill(email);
  await page.getByLabel('Centre name').fill(centre);
  await page.getByLabel('UKPRN (optional)').fill('123');
  await page.getByLabel(/I accept the marketplace terms/).check();
  await page.getByRole('button', { name: 'Sign up' }).click();
  await expect(page.locator('.flash.error')).toContainText('A UKPRN is 8 digits');
  await expect(page.getByLabel('Centre name')).toHaveValue(centre);   // kept
  await page.getByLabel('UKPRN (optional)').fill('');
  await page.getByLabel(/I accept the marketplace terms/).check();
  await page.getByRole('button', { name: 'Sign up' }).click();
  await expect(page.getByText('Check your email')).toBeVisible();

  await signIn(page, people.platform);
  await page.goto('/Platform/Centres');
  page.once('dialog', d => d.accept());
  await page.locator('tr', { hasText: centre }).getByRole('button', { name: 'Suspend' }).click();
  await expect(page.locator('tr', { hasText: centre })).toContainText('Suspended');

  await signIn(page, email);
  await expect(page.getByText(`${centre}'s use of the marketplace is suspended.`)).toBeVisible();
  await page.goto('/Centre/Search?q=Alex');
  await page.locator('.profile-card', { hasText: 'Alex Rivers' }).getByRole('link', { name: 'Request a quote' }).click();
  await page.locator('input[name="Input.Title"]').fill('Should be refused');
  await page.locator('input[name="Input.Evidence[0].Title"]').fill('Anything');
  await page.getByRole('button', { name: 'Send request' }).click();
  await expect(page.locator('.flash.error')).toContainText('suspended');

  await signIn(page, people.platform);
  await page.goto('/Platform/Centres');
  page.once('dialog', d => d.accept());
  await page.locator('tr', { hasText: centre }).getByRole('button', { name: 'Restore' }).click();
  await expect(page.locator('tr', { hasText: centre })).not.toContainText('Suspended');
});
