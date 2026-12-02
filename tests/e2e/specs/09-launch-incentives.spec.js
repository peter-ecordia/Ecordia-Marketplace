// @ts-check
// Script 9: launch incentives (Peter's "Assessor Marketplace – Launch Incentives", v1, 2 Dec 2026): a free period
// for new assessors (one each: email, mobile, card), referral rewards, free bookings for centres, the nightly
// register routines, qualifications not on the national register, and the platform settings.
const { test, expect } = require('@playwright/test');
const { people, signIn, newEmail, emailsTo, run, PORTAL, waitForSubject } = require('../lib/assess');

test.describe.configure({ mode: 'serial' });

const id = run();
const mobile = n => `07700 ${String(Date.now() + n).slice(-6)}`;
const referrer = { email: `e2e.referrer.${id}@example.test`, mobile: mobile(1), name: `Rhys Referrer${id}` };
const referred = { email: `e2e.referred.${id}@example.test`, mobile: mobile(2), name: `Sian Referred${id}` };
let referralLink = '';

/** Signs up a new assessor (optionally from a referral link), sets a rate and starts a yearly listing. */
async function newListedAssessor(page, who, { link, card = 'new' } = {}) {
  await page.goto(link ?? '/Join/Assessor');
  const [first, last] = who.name.split(' ');
  await page.getByLabel('First name', { exact: true }).fill(first);
  await page.getByLabel('Last name', { exact: true }).fill(last);
  await page.getByLabel('Your personal email').fill(who.email);
  await page.getByLabel('Mobile number').fill(who.mobile);
  await page.getByLabel(/I accept the marketplace terms/).check();
  await page.getByLabel(/I accept the data processing agreement/).check();
  await page.getByRole('button', { name: 'Sign up' }).click();
  const mail = await newEmail(who.email, 0);
  await page.goto(mail.link);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await page.goto('/Assessor/Profile');
  await page.getByLabel('Hourly rate (£)').fill('30');
  await page.getByRole('button', { name: 'Save' }).click();
  await page.goto('/Assessor/Listing?item=listing-year');
  return async () => {
    await page.getByRole('button', { name: /Start my 3-month free period|Pay .* by card/ }).click();
    await page.locator(`input[name="card"][value="${card}"]`).check();
    await page.getByRole('button', { name: 'Pay with test card' }).click();
  };
}

test('9.1 Sign-up needs a UK mobile; a new assessor\'s listing is free for the first months', async ({ page }) => {
  await page.goto('/Join/Assessor');
  await expect(page.getByText('Free for your first 3 months.')).toBeVisible();
  await page.getByLabel('First name', { exact: true }).fill('No');
  await page.getByLabel('Last name', { exact: true }).fill('Mobile');
  await page.getByLabel('Your personal email').fill(`e2e.nomobile.${id}@example.test`);
  await page.getByLabel('Mobile number').fill('0113 496 0000');
  await page.getByLabel(/I accept the marketplace terms/).check();
  await page.getByLabel(/I accept the data processing agreement/).check();
  await page.getByRole('button', { name: 'Sign up' }).click();
  await expect(page.locator('.flash.error')).toContainText('Enter your UK mobile number');

  const start = await newListedAssessor(page, referrer);
  await expect(page.getByText(/Free for your first 3 months: to pay today £0/)).toBeVisible();
  await start();
  await expect(page.getByText(/Your free period runs until/)).toBeVisible();
});

test('9.2 Once listed, the assessor has a referral link; a sign-up through it is recorded', async ({ page }) => {
  await signIn(page, referrer.email);
  await page.goto('/Assessor/Referrals');
  referralLink = (await page.locator('#ref-link').textContent())?.trim() ?? '';
  expect(referralLink).toMatch(/\/Join\/Assessor\?ref=[A-Z0-9]{8}$/);

  await page.goto('/SignOut');
  const link = new URL(referralLink).pathname + new URL(referralLink).search;
  await page.goto(link);
  await expect(page.getByLabel('Referral code (optional)')).toHaveValue(referralLink.split('ref=')[1]);
  const start = await newListedAssessor(page, referred, { link });
  await start();
  await expect(page.getByText(/Your free period runs until/)).toBeVisible();

  await signIn(page, referrer.email);
  await page.goto('/Assessor/Referrals');
  await expect(page.locator('tr', { hasText: referred.name })).toContainText('In their free period');
  await expect(page.locator('.card', { hasText: 'In their free period' })).toContainText('1');
});

test('9.3 The referred assessor\'s first payment after their free period earns the referrer free months', async ({ page, request }) => {
  await signIn(page, referrer.email);
  await page.goto('/Assessor/Listing');
  const before = (await page.locator('.note', { hasText: 'free period until' }).textContent()) ?? '';
  const count = emailsTo(referrer.email).length;
  const res = await request.post(`${PORTAL}/dev/assess/end-free-period`, { form: { email: referred.email } });
  expect(res.ok()).toBeTruthy();
  const mail = await newEmail(referrer.email, count, 75_000);   // the jobs take the first payment (every 20 s)
  expect(mail.subject).toBe('You\'ve earned 2 free months');
  await page.goto('/Assessor/Referrals');
  await expect(page.locator('tr', { hasText: referred.name })).toContainText('Paid: you earned free months');
  await expect(page.locator('.card', { hasText: 'Free months earned' })).toContainText('2');
  await expect(page.locator('.card', { hasText: 'Free months still to come' })).toContainText('2');
  // The referrer's next payment moved back 2 months.
  const trialEnd = /until (\d+ \w+ \d{4})/.exec(before)?.[1];
  const next = await page.locator('.card', { hasText: 'Your next payment' }).locator('.v').textContent();
  expect(new Date(next ?? '').getTime() - new Date(trialEnd ?? '').getTime()).toBeGreaterThan(55 * 24 * 3600 * 1000);
});

test('9.4 Ecordia withdraws the reward after a refund, while its free months haven\'t started', async ({ page }) => {
  await signIn(page, people.platform);
  await page.goto('/Platform/Incentives');
  const row = page.locator('tr', { hasText: referred.name });
  await expect(row).toContainText('Paid: you earned free months');
  page.once('dialog', d => d.accept());
  await row.getByRole('button', { name: 'Withdraw reward' }).click();
  await expect(page.getByText('Reward withdrawn and the referrer told.')).toBeVisible();
  await signIn(page, referrer.email);
  await page.goto('/Assessor/Referrals');
  await expect(page.locator('tr', { hasText: referred.name })).toContainText('Reward withdrawn');
});

test('9.5 Must NOT: one free period each (same mobile or same card); referring yourself doesn\'t count', async ({ page }) => {
  // Same mobile as the referrer, signing up through the referrer's own link: no free period, and not a referral.
  const twin = { email: `e2e.twin.${id}@example.test`, mobile: referrer.mobile, name: `Rhys Twin${id}` };
  const link = new URL(referralLink).pathname + new URL(referralLink).search;
  await page.goto('/SignOut');
  await newListedAssessor(page, twin, { link });
  await expect(page.getByText(/No free period: A free period has already been given to this email address or mobile number./)).toBeVisible();
  await signIn(page, referrer.email);
  await page.goto('/Assessor/Referrals');
  await expect(page.locator('tr', { hasText: twin.name })).toContainText('Not counted (your own account)');

  // A new email and mobile, but a card that has had a free period: the listing starts now.
  const card = { email: `e2e.card.${id}@example.test`, mobile: mobile(3), name: `Carys Card${id}` };
  await page.goto('/SignOut');
  const start = await newListedAssessor(page, card, { card: 'repeat' });
  await start();
  await waitForSubject(card.email, 'Your listing has started');
  await page.goto('/Assessor/Listing');
  await expect(page.getByText(/You're in your free period until/)).toHaveCount(0);
});

test('9.6 A new centre gets free bookings: no booking fee, and the quote says how many are left', async ({ page }) => {
  const centreEmail = `e2e.freecentre.${id}@example.test`;
  await page.goto('/Join/Centre');
  await page.getByLabel('Your first name').fill('Fran');
  await page.getByLabel('Your last name').fill('Free');
  await page.getByLabel('Your work email').fill(centreEmail);
  await page.getByLabel('Centre name').fill(`E2E Free Centre ${id}`);
  await page.getByLabel(/I accept the marketplace terms/).check();
  await page.getByRole('button', { name: 'Sign up' }).click();
  const mail = await newEmail(centreEmail, 0);
  await page.goto(mail.link);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByText(/3 free bookings left:/)).toBeVisible();

  await page.goto('/Centre/Search?q=Alex');
  await page.locator('.profile-card', { hasText: 'Alex Rivers' }).getByRole('link', { name: 'Request a quote' }).click();
  await page.locator('input[name="Input.Title"]').fill(`Free booking ${id}`);
  await page.locator('input[name="Input.Evidence[0].Title"]').fill('Witness statement');
  await page.getByRole('button', { name: 'Send request' }).click();
  const url = new URL(page.url()).pathname;

  await signIn(page, people.assessor);
  await page.goto(`/Assessor/Jobs/${url.split('/').pop()}`);
  for (let i = 0; i < 8; i++) {
    await page.locator(`input[name="lines[${i}].Quantity"]`).first().fill('');
    await page.locator(`input[name="lines[${i}].Rate"]`).first().fill('');
  }
  await page.locator('select[name="lines[0].Kind"]').first().selectOption('per_assessment');
  await page.locator('input[name="lines[0].Quantity"]').first().fill('1');
  await page.locator('input[name="lines[0].Rate"]').first().fill('100');
  await page.getByRole('button', { name: 'Send quote' }).click();
  await expect(page.locator('table.quote')).toContainText('waived');
  await expect(page.locator('table.quote tr.total')).toContainText('£120');   // £100 + VAT, no fee

  await signIn(page, centreEmail);
  await page.goto(url);
  await expect(page.getByText('This is one of your free bookings: no booking fee. You\'ll have 2 free bookings left after this.')).toBeVisible();
  await page.getByRole('button', { name: 'Approve and pay by card' }).click();
  await expect(page.getByText('Hold of £120 on your card')).toBeVisible();
  await page.getByRole('button', { name: 'Pay with test card' }).click();
  await expect(page.locator('.chip', { hasText: 'Booked' })).toBeVisible();
  await page.goto('/Centre');
  await expect(page.getByText(/2 free bookings left:/)).toBeVisible();
});

test('9.7 The registers update by hand from the platform (live Skills England, LARS and Ofqual feeds plus the practice ones); aims follow the date rules; nothing is removed', async ({ page }) => {
  test.setTimeout(300_000);   // the live feeds are large: about 30 seconds
  await signIn(page, people.platform);
  await page.goto('/Platform/Registers');
  await page.getByRole('button', { name: 'Update standards now' }).click();
  await expect(page.getByText(/Updated: \d+ added, \d+ changed, \d+ withdrawn \(still choosable\)/)).toBeVisible({ timeout: 120_000 });
  await page.getByRole('button', { name: 'Update learning aims now' }).click();
  await expect(page.getByText(/Updated: \d+ added, \d+ changed, \d+ withdrawn/)).toBeVisible({ timeout: 120_000 });
  await expect(page.locator('table.data tr', { hasText: 'Learning aims' }).first()).toContainText('Done');

  await signIn(page, referrer.email);
  await page.goto('/Assessor/Skills?kind=aim&q=(practice)');
  await expect(page.getByText('Diploma in Future Care Skills, regulated early (practice)')).toBeVisible();   // regulated, operating later
  await expect(page.getByText('Certificate in Not Yet Started (practice)')).toHaveCount(0);                  // neither date reached
  await page.goto('/Assessor/Skills?kind=standard&q=(practice)');
  await expect(page.getByText('Retail manager (practice)')).toBeVisible();                                   // closed standards stay choosable
  // From the live feeds: a Northern Ireland qualification only Ofqual lists (not in LARS), found by its number.
  await page.goto('/Assessor/Skills?kind=aim&q=61073398');
  await expect(page.getByText('OCN NI Level 3 Diploma in Health and Social Care Practice (Northern Ireland)')).toBeVisible();
  await page.goto('/Assessor/Skills?kind=standard&q=ST0299');
  await expect(page.getByText('Pharmacy services assistant')).toBeVisible();
});

test('9.8 A qualification not on the national register shows as such for centres to check', async ({ page }) => {
  await signIn(page, referrer.email);
  await page.goto('/Assessor/Skills');
  await page.locator('input[name="title"]').fill(`Level 3 Award in Practice Testing ${id}`);
  await page.locator('input[name="awardingBody"]').fill('Practice Body');
  await page.getByRole('button', { name: 'Add', exact: true }).click();
  await expect(page.getByText('Added. It shows on your profile as not on the national register.')).toBeVisible();

  await signIn(page, people.booker);
  await page.goto(`/Centre/Search?q=${encodeURIComponent('Practice Testing ' + id)}`);
  await expect(page.locator('.profile-card', { hasText: referrer.name })).toContainText('not on the national register');
  await page.locator('.profile-card', { hasText: referrer.name }).getByRole('link', { name: 'View profile' }).click();
  await expect(page.getByText('Check these yourself before booking')).toBeVisible();
});

test('9.9 Ecordia changes the incentives; nonsense is refused; changes are logged with old and new values', async ({ page }) => {
  await signIn(page, people.platform);
  await page.goto('/Platform/Incentives');
  await page.locator('input[name="freeMonths"]').fill('99');
  await page.getByRole('button', { name: 'Save' }).click();
  // The browser refuses it first (the field allows 0 to 24); the server refuses it too if sent anyway.
  expect(await page.locator('input[name="freeMonths"]').evaluate(e => /** @type {HTMLInputElement} */ (e).validity.rangeOverflow)).toBe(true);
  await page.locator('input[name="freeMonths"]').evaluate(e => e.removeAttribute('max'));
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.locator('.flash.error')).toContainText('The free period must be 0 to 24 months');
  await page.locator('input[name="freeMonths"]').fill('2');
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByText(/Saved. New sign-ups, referrals and centres get these from now/)).toBeVisible();
  await page.goto('/Platform/Audit?q=incentive.free_period_months');
  await expect(page.getByText('3 -> 2').first()).toBeVisible();
  await page.goto('/Platform/Incentives');
  await page.locator('input[name="freeMonths"]').fill('3');
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByText(/Saved./)).toBeVisible();
});

test('9.10 Must NOT: an assessor who hasn\'t paid has no referral link; others can\'t open the incentives page', async ({ page }) => {
  const unpaid = { email: `e2e.unpaid.${id}@example.test`, mobile: mobile(4), name: `Una Unpaid${id}` };
  await page.goto('/SignOut');
  await newListedAssessor(page, unpaid);
  await page.goto('/Assessor/Referrals');
  await expect(page.getByText('Your referral link appears here once your listing is paid for.')).toBeVisible();
  await page.goto('/Platform/Incentives');
  await expect(page).toHaveURL(/\/Choose/);
});
