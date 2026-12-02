// @ts-check
// Script 1: signing in and choosing where to work, for every role.
const { test, expect } = require('@playwright/test');
const { people, signIn, emailsTo } = require('../lib/assess');

test('1.1 The home page explains the marketplace and offers both sign-ups', async ({ page }) => {
  await page.goto('/');
  await expect(page.getByRole('heading', { name: /Freelance assessors, booked and paid/ })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Sign up your centre' }).first()).toBeVisible();
  await expect(page.getByRole('link', { name: 'Sign up as an assessor' }).first()).toBeVisible();
});

test('1.2 An unknown address gets the same "check your email" answer and no email', async ({ page }) => {
  const nobody = `nobody.${Date.now()}@example.test`;
  await page.goto('/SignIn');
  await page.getByLabel('Email address').fill(nobody);
  await page.getByRole('button', { name: 'Email me a sign-in link' }).click();
  await expect(page.getByText('Check your email')).toBeVisible();
  expect(emailsTo(nobody)).toHaveLength(0);
});

test('1.3 An assessor lands in the freelance portal', async ({ page }) => {
  await signIn(page, people.assessor);
  await expect(page).toHaveURL(/\/Assessor$/);
  await expect(page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: 'Your listing' })).toBeVisible();
});

test('1.4 A centre admin lands on the centre dashboard', async ({ page }) => {
  await signIn(page, people.centreAdmin);
  await expect(page).toHaveURL(/\/Centre$/);
  await expect(page.getByRole('heading', { name: 'Practice Training Centre' })).toBeVisible();
});

test('1.5 The platform team gets the Platform pages', async ({ page }) => {
  await signIn(page, people.platform);
  await expect(page).toHaveURL(/\/Platform$/);
  await expect(page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: 'Prices and fees' })).toBeVisible();
});

test('1.6 A used sign-in link doesn\'t work twice', async ({ page }) => {
  const before = emailsTo(people.booker).length;
  await page.goto('/SignIn');
  await page.getByLabel('Email address').fill(people.booker);
  await page.getByRole('button', { name: 'Email me a sign-in link' }).click();
  const { newEmail } = require('../lib/assess');
  const mail = await newEmail(people.booker, before);
  await page.goto(mail.link);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page).toHaveURL(/\/Centre$/);
  await page.goto('/SignOut');
  await page.goto(mail.link);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByText('That sign-in link has expired or was already used')).toBeVisible();
});

test('1.7 Each role is kept out of the others\' pages', async ({ page }) => {
  await signIn(page, people.assessor);
  for (const url of ['/Centre', '/Centre/Search', '/Platform', '/Platform/Prices']) {
    await page.goto(url);
    await expect(page, `${url} for an assessor`).toHaveURL(/\/Choose/);
    // The switcher page itself works (it once failed for anyone with a freelance account).
    await expect(page.getByRole('heading', { name: 'Where do you want to work?' })).toBeVisible();
    await expect(page.getByRole('button', { name: /Freelance portal/ })).toBeVisible();
  }
  await signIn(page, people.booker);
  for (const url of ['/Assessor', '/Platform']) {
    await page.goto(url);
    await expect(page, `${url} for a booker`).toHaveURL(/\/Choose/);
    await expect(page.getByRole('button', { name: /Practice Training Centre/ })).toBeVisible();
  }
});

test('1.8 Signed out, every page asks you to sign in', async ({ page }) => {
  for (const url of ['/Assessor', '/Centre/Bookings', '/Platform']) {
    await page.goto(url);
    await expect(page, url).toHaveURL(/\/SignIn/);
  }
});
