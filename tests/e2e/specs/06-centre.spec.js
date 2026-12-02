// @ts-check
// Script 6: the centre's own screens: team (admins only), verifying an assessor, connections, reports, and cancelling
// after work has started (the assessor claims time so far).
const { test, expect } = require('@playwright/test');
const { people, signIn, newEmail, run } = require('../lib/assess');

test('6.1 Only admins manage the team; a booker sees why', async ({ page }) => {
  await signIn(page, people.booker);
  await page.goto('/Centre/Team');
  await expect(page.getByRole('heading', { name: 'Add someone' })).toHaveCount(0);
  await page.getByText('Can\'t find a button?').click();
  await expect(page.getByText('only your centre\'s admins manage the team')).toBeVisible();

  const email = `e2e.booker.${run()}@example.test`;
  await signIn(page, people.centreAdmin);
  await page.goto('/Centre/Team');
  await page.locator('input[name="firstName"]').fill('Robin');
  await page.locator('input[name="lastName"]').fill('Newperson');
  await page.locator('input[name="email"]').fill(email);
  await page.getByRole('button', { name: 'Add' }).click();
  await expect(page.getByText(`Robin Newperson added. They sign in with ${email}.`)).toBeVisible();
  const mail = await newEmail(email, 0);
  expect(mail.subject).toContain('Practice Training Centre');
  page.once('dialog', d => d.accept());
  await page.locator('tr', { hasText: email }).getByRole('button', { name: 'Remove' }).click();
  await expect(page.getByText('Removed from the team.')).toBeVisible();
});

test('6.2 Verifying credentials is recorded once per centre', async ({ page }) => {
  await signIn(page, people.centreAdmin);
  await page.goto('/Centre/Search?q=Priya');
  await page.locator('.profile-card', { hasText: 'Priya Shah' }).getByRole('link', { name: 'View profile' }).click();
  const button = page.getByRole('button', { name: 'I\'ve checked their credentials' });
  if (await button.count()) {
    page.once('dialog', d => d.accept());
    await button.click();
    await expect(page.getByText('your centre\'s check is recorded')).toBeVisible();
  }
  await expect(page.getByText('Your centre has confirmed this assessor\'s credentials.')).toBeVisible();
  await expect(page.locator('.chip', { hasText: 'Verified' }).first()).toBeVisible();
});

test('6.3 Only admins make connection codes', async ({ page }) => {
  await signIn(page, people.booker);
  await page.goto('/Centre/Settings');
  await expect(page.getByRole('button', { name: 'Make a connection code' })).toHaveCount(0);
  await expect(page.getByText('Only your centre\'s admins can connect or disconnect systems.')).toBeVisible();
});

test('6.4 Reports show spend, turnaround and assessor performance, and download for audit', async ({ page }) => {
  await signIn(page, people.centreAdmin);
  await page.goto('/Centre/Reports');
  await expect(page.getByText('Spent (12 months, including fees and VAT)')).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Assessor performance' })).toBeVisible();
  const download = page.waitForEvent('download');
  await page.getByRole('link', { name: 'Download bookings for audit (CSV)' }).click();
  const file = await download;
  expect(file.suggestedFilename()).toMatch(/^ecordia-assess-bookings-.*\.csv$/);
});

test('6.5 Cancelling after the work started: the assessor claims time so far, and the centre reviews it', async ({ page }) => {
  await signIn(page, people.booker);
  await page.goto('/Centre/Search?q=Alex');
  await page.locator('.profile-card', { hasText: 'Alex Rivers' }).getByRole('link', { name: 'Request a quote' }).click();
  await page.locator('input[name="Input.Title"]').fill(`Cancel after start ${run()}`);
  await page.locator('input[name="Input.Evidence[0].Title"]').fill('Observation plan');
  await page.getByRole('button', { name: 'Send request' }).click();
  const url = new URL(page.url()).pathname;
  const id = url.split('/').pop();

  await signIn(page, people.assessor);
  await page.goto(`/Assessor/Jobs/${id}`);
  for (let i = 0; i < 8; i++) {
    await page.locator(`input[name="lines[${i}].Quantity"]`).first().fill('');
    await page.locator(`input[name="lines[${i}].Rate"]`).first().fill('');
  }
  await page.locator('select[name="lines[0].Kind"]').first().selectOption('hourly');
  await page.locator('input[name="lines[0].Quantity"]').first().fill('4');
  await page.locator('input[name="lines[0].Rate"]').first().fill('35');
  await page.getByRole('button', { name: 'Send quote' }).click();

  await signIn(page, people.centreAdmin);
  await page.goto(url);
  await page.getByRole('button', { name: 'Approve and pay by card' }).click();
  if (page.url().includes('/dev/stripe/checkout')) await page.getByRole('button', { name: 'Pay with test card' }).click();
  await expect(page.locator('.chip', { hasText: 'Booked' })).toBeVisible();

  await signIn(page, people.assessor);
  await page.goto(`/Assessor/Jobs/${id}`);
  await page.getByRole('button', { name: 'Start' }).click();
  await expect(page.locator('.chip', { hasText: 'In progress' })).toBeVisible();

  await signIn(page, people.centreAdmin);
  await page.goto(url);
  await page.getByText('Cancel this booking').click();
  await expect(page.getByText('The assessor has started, so they\'re paid for their time and expenses so far.')).toBeVisible();
  page.once('dialog', d => d.accept());
  await page.getByRole('button', { name: 'Cancel the booking' }).click();
  await expect(page.locator('.chip', { hasText: 'Cancelled: claim for work so far' })).toBeVisible();

  await signIn(page, people.assessor);
  await page.goto(`/Assessor/Jobs/${id}`);
  await expect(page.getByRole('heading', { name: 'Claim your time and expenses so far' })).toBeVisible();
  await page.locator('input[name="claims[0].Quantity"]').fill('1.5');
  await page.getByRole('button', { name: 'Send claim' }).click();
  await expect(page.locator('.chip', { hasText: 'Work submitted' })).toBeVisible();

  await signIn(page, people.centreAdmin);
  await page.goto(url);
  await page.getByRole('button', { name: 'Approve the work and pay now' }).click();
  await expect(page.locator('.chip', { hasText: 'Paid' })).toBeVisible();
  // 1.5 h x £35 = £52.50 + VAT £10.50 = £63; fee is the £5 minimum + £1 VAT.
  await expect(page.locator('dl.summary')).toContainText('£69');
});
