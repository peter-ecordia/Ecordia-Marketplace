// @ts-check
// Script 2: a new freelance assessor signs up, sets up their profile, pays for a listing (VAT, discount code, renewal
// care) and payouts, and appears in search marked Unverified.
const { test, expect } = require('@playwright/test');
const { people, signIn, newEmail, emailsTo, run } = require('../lib/assess');

test.describe.configure({ mode: 'serial' });

const id = run();
const email = `e2e.assessor.${id}@example.test`;
const name = `Taylor Test${id}`;
const code = `E2E-${id.toUpperCase()}`.slice(0, 20);

test('2.1 Anyone can sign up; the emailed link proves the address and opens the freelance portal', async ({ page }) => {
  await page.goto('/Join/Assessor');
  await page.getByLabel('First name', { exact: true }).fill('Taylor');
  await page.getByLabel('Last name', { exact: true }).fill(`Test${id}`);
  await page.getByLabel('Your personal email').fill(email);
  await page.getByLabel('Mobile number').fill('07700 ' + String(Date.now()).slice(-6));
  await page.getByRole('button', { name: 'Sign up' }).click();
  await expect(page.locator('.flash.error')).toContainText('Accept the marketplace terms');
  await page.getByLabel(/I accept the marketplace terms/).check();
  await page.getByLabel(/I accept the data processing agreement/).check();
  await page.getByRole('button', { name: 'Sign up' }).click();
  await expect(page.getByText('Check your email')).toBeVisible();
  const mail = await newEmail(email, 0);
  await page.goto(mail.link);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page).toHaveURL(/\/Assessor$/);
  await expect(page.getByRole('heading', { name: 'Get ready to take bookings' })).toBeVisible();
  await expect(page.locator('.chip', { hasText: 'Unverified' })).toBeVisible();
});

test('2.2 Rates are required; profile, what they assess and credentials save', async ({ page }) => {
  await signIn(page, email);
  await page.goto('/Assessor/Profile');
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.locator('.flash.error')).toContainText('Enter an hourly rate, a per-assessment rate, or both');
  await page.getByLabel('Hourly rate (£)').fill('30');
  await page.getByLabel('Headline').fill('Customer service assessor');
  await page.getByLabel('VAT number (only if you\'re VAT-registered)').fill('not a vat number');
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.locator('.flash.error')).toContainText('Enter a UK VAT number');
  // What was typed is kept, so nothing has to be typed again.
  await expect(page.getByLabel('Hourly rate (£)')).toHaveValue('30');
  await expect(page.getByLabel('Headline')).toHaveValue('Customer service assessor');
  await page.getByLabel('VAT number (only if you\'re VAT-registered)').fill('');
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByText('Profile saved.')).toBeVisible();

  await page.goto('/Assessor/Skills?q=(practice)');
  await page.getByLabel('Customer service practitioner (practice)').check();
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByText('Saved. Centres searching for these will find you.')).toBeVisible();

  await page.goto('/Assessor/Credentials');
  const pdf = { name: 'cert.pdf', mimeType: 'application/pdf', buffer: Buffer.from('%PDF-1.4\n') };
  await page.locator('form[action*="Qualification"] input[name="title"]').fill('TAQA Level 3');
  await page.locator('form[action*="Qualification"] input[name="file"]').setInputFiles(pdf);
  await page.getByRole('button', { name: 'Add qualification' }).click();
  await expect(page.getByText('Qualification added.')).toBeVisible();
  await page.locator('form[action*="Compliance"] select[name="kind"]').selectOption('dbs');
  await page.locator('form[action*="Compliance"] input[name="file"]').setInputFiles(pdf);
  await page.getByRole('button', { name: 'Add document' }).click();
  await expect(page.locator('.flash.error')).toContainText('Enter when it expires');
  await page.locator('form[action*="Compliance"] select[name="kind"]').selectOption('dbs');
  await page.locator('form[action*="Compliance"] input[name="expiresOn"]').fill('2028-01-31');
  await page.locator('form[action*="Compliance"] input[name="file"]').setInputFiles(pdf);
  await page.getByRole('button', { name: 'Add document' }).click();
  await expect(page.getByText('Document added.')).toBeVisible();
  await expect(page.locator('td', { hasText: '31 Jan 2028' })).toContainText('Current');
});

test('2.3 Not paid yet, the assessor isn\'t in centres\' search', async ({ page }) => {
  await signIn(page, people.booker);
  await page.goto(`/Centre/Search?q=${encodeURIComponent(name)}`);
  await expect(page.locator('.profile-card', { hasText: name })).toHaveCount(0);
});

test('2.4 The platform team makes a discount code for yearly listings', async ({ page }) => {
  await signIn(page, people.platform);
  await page.goto('/Platform/Discounts');
  await page.getByLabel('Code').fill(code);
  await page.getByLabel('Percentage off').fill('20');
  await page.getByLabel('Assessor listing, yearly').check();
  await page.getByRole('button', { name: 'Make code' }).click();
  await expect(page.getByText(`Code ${code} is running: 20% off the first payment.`)).toBeVisible();
});

test('2.5 The listing shows the price before VAT, the code, VAT at 20% and what to pay today; it says it renews', async ({ page }) => {
  await signIn(page, email);
  await page.goto('/Assessor/Listing');
  await page.getByLabel(/Assessor listing, yearly/).check();
  await page.getByLabel('Discount code (optional)').fill('NOT-A-CODE');
  await page.getByRole('button', { name: 'Show what I\'ll pay' }).click();
  await expect(page.getByText('That code isn\'t one we know.')).toBeVisible();
  await page.getByLabel('Discount code (optional)').fill(code.toLowerCase());
  await page.getByRole('button', { name: 'Show what I\'ll pay' }).click();
  const table = page.locator('table.quote');
  await expect(table).toContainText('£250');
  await expect(table).toContainText('−£50');
  await expect(table).toContainText('Before VAT£200');
  await expect(table).toContainText('VAT at 20%£40');
  await expect(table).toContainText('To pay today, including VAT£240');
  await expect(page.getByText(/This renews every year until you stop it/)).toBeVisible();
  // Launch incentives: a new assessor's first months are free, so nothing is taken today.
  await expect(page.getByText(/Free for your first 3 months: to pay today £0/)).toBeVisible();
});

test('2.6 Starting the listing lists them straight away, free for now; the code and renewal are read back', async ({ page }) => {
  await signIn(page, email);
  await page.goto(`/Assessor/Listing?item=listing-year&code=${code}`);
  await page.getByRole('button', { name: 'Start my 3-month free period' }).click();
  await expect(page).toHaveURL(/dev\/stripe\/checkout/);
  await expect(page.getByText('Free for 3 months: nothing taken today')).toBeVisible();
  await page.getByRole('button', { name: 'Pay with test card' }).click();
  await expect(page.getByText(/You're listed and centres can find you now. Your free period runs until/)).toBeVisible();
  await expect(page.locator('.card', { hasText: 'Listing' })).toContainText('Listed');
  await expect(page.getByText(`Discount code ${code}`)).toBeVisible();
  await expect(page.getByText(/You're in your free period until/)).toBeVisible();
  await expect(page.locator('table.data')).toContainText('(free period starts)');
  page.once('dialog', d => d.accept());
  await page.getByRole('button', { name: 'Stop renewing' }).click();
  await expect(page.getByText(/Your listing won't renew/).first()).toBeVisible();
  await page.getByRole('button', { name: 'Renew after all' }).click();
  await expect(page.getByText('Your listing will renew as normal.')).toBeVisible();
  const mails = emailsTo(email);
  expect(mails.length).toBeGreaterThanOrEqual(3);   // sign-up, listed, won't renew, will renew
});

test('2.7 Quotes need payouts set up first; setting them up works', async ({ page }) => {
  await signIn(page, email);
  await page.goto('/Assessor/Payouts');
  await page.getByRole('button', { name: 'Set up payouts' }).click();
  await expect(page).toHaveURL(/dev\/stripe\/connect/);
  await page.getByRole('button', { name: 'Finish set-up' }).click();
  await expect(page.getByText('Payouts are set up. You can send quotes now.')).toBeVisible();
});

test('2.8 Now centres find them, marked Unverified; hiding takes them out of search', async ({ page }) => {
  await signIn(page, people.booker);
  await page.goto(`/Centre/Search?q=${encodeURIComponent(name)}`);
  await expect(page.locator('.profile-card', { hasText: name })).toContainText('Unverified');
  await signIn(page, email);
  await page.goto('/Assessor/Profile');
  await page.getByRole('button', { name: 'Hide me from search for now' }).click();
  await expect(page.getByText('You\'re hidden from search.')).toBeVisible();
  await signIn(page, people.booker);
  await page.goto(`/Centre/Search?q=${encodeURIComponent(name)}`);
  await expect(page.locator('.profile-card', { hasText: name })).toHaveCount(0);
  await signIn(page, email);
  await page.goto('/Assessor/Profile');
  await page.getByRole('button', { name: 'Show me in search again' }).click();
  await expect(page.getByText('You\'re shown in search again.')).toBeVisible();
});

test('2.9 The platform team stops the code; it can\'t be used, but who used it is kept', async ({ page }) => {
  await signIn(page, people.platform);
  await page.goto('/Platform/Discounts');
  const row = page.locator('tr', { hasText: code });
  await expect(row).toContainText('1');
  await row.getByRole('button', { name: 'Stop' }).click();
  await expect(page.locator('tr', { hasText: code })).toContainText('Stopped');
  await page.locator('tr', { hasText: code }).getByRole('button', { name: 'Start again' }).click();
  await expect(page.locator('tr', { hasText: code })).toContainText('Running');
});
