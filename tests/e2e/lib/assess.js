// @ts-check
// Shared helpers: the two addresses, the practice partner, signing in through the emailed links (read from dev-emails)
// and choosing where to work.
const fs = require('node:fs');
const path = require('node:path');
const { expect } = require('@playwright/test');

const ROOT = path.resolve(__dirname, '..', '..', '..');
const PORTAL = (process.env.PORTAL_URL || 'http://localhost:5290').replace(/\/$/, '');
const API = (process.env.API_URL || 'http://localhost:5280').replace(/\/$/, '');
const EMAILS = process.env.DEV_EMAILS || path.join(ROOT, 'dev-emails');
const KEY = 'ea_practice_eportfolio_key_for_development_only_0001';
const CENTRE = 'practice-centre-1';

const people = {
  assessor: 'assessor@assess.test',      // Alex Rivers: verified, VAT-registered, payouts ready
  assessor2: 'new.assessor@assess.test', // Priya Shah: unverified
  lapsed: 'lapsed.assessor@assess.test', // Chris Okafor: expired DBS
  centreAdmin: 'centre@assess.test',     // Sam Patel, admin of Practice Training Centre
  booker: 'booker@assess.test',          // Jo Morgan, booker at Practice Training Centre
  platform: 'platform@assess.test',
};

const safe = email => email.replace(/[^A-Za-z0-9]/g, '_');
const emailsTo = email => fs.existsSync(EMAILS) ? fs.readdirSync(EMAILS).filter(f => f.endsWith(`-${safe(email)}.html`)).sort() : [];

/**
 * Waits for a new email to this address (after `before` of them); returns its subject, link and body. With `match`,
 * only an email it accepts counts (sign-in links, so a message alert or booking email sent by the jobs at the same
 * moment isn't taken for one).
 */
async function newEmail(email, before, timeout = 15_000, match = null) {
  const end = Date.now() + timeout;
  while (Date.now() < end) {
    const files = emailsTo(email);
    for (let i = files.length - 1; i >= before; i--) {
      const text = fs.readFileSync(path.join(EMAILS, files[i]), 'utf8');
      const mail = { subject: /Subject: (.*) -->/.exec(text)?.[1] ?? '', link: /Link: (.*) -->/.exec(text)?.[1] ?? null, replyTo: /Reply-To: (.*) -->/.exec(text)?.[1] ?? null, text };
      if (!match || match(mail)) return mail;
    }
    await new Promise(r => setTimeout(r, 250));
  }
  throw new Error(`No new email to ${email}`);
}

/** Signs in through the emailed link, then opens `place` ("Freelance portal", a centre's name, "Ecordia platform") if asked. */
async function signIn(page, email, place) {
  const before = emailsTo(email).length;
  await page.goto('/SignOut');
  await page.goto('/SignIn');
  await page.getByLabel('Email address').fill(email);
  await page.getByRole('button', { name: 'Email me a sign-in link' }).click();
  await expect(page.getByText('Check your email')).toBeVisible();
  const mail = await newEmail(email, before, 15_000, m => (m.link ?? '').includes('/SignInLink?'));
  await page.goto(mail.link);
  await page.getByRole('button', { name: 'Sign in' }).click();
  if (place && page.url().includes('/Choose')) await page.getByRole('button', { name: new RegExp(place) }).click();
}

/** The partner API with the practice key, acting for the practice centre unless told otherwise. */
async function api(method, url, body, { centre = CENTRE, key = KEY } = {}) {
  const headers = { 'Content-Type': 'application/json' };
  if (key) headers.Authorization = `Bearer ${key}`;
  if (centre) headers['Ecordia-Centre'] = centre;
  const res = await fetch(API + url, { method, headers, body: body === undefined ? undefined : JSON.stringify(body) });
  const text = await res.text();
  let json = null; try { json = text ? JSON.parse(text) : null; } catch { json = text; }
  return { status: res.status, json };
}

const run = () => Date.now().toString(36);

/** Waits until an email with this subject reaches the address (any time, not only the latest). */
async function waitForSubject(email, subject, timeout = 15_000) {
  const end = Date.now() + timeout;
  while (Date.now() < end) {
    for (const f of emailsTo(email))
      if ((/Subject: (.*) -->/.exec(fs.readFileSync(path.join(EMAILS, f), "utf8"))?.[1] ?? "") === subject) return true;
    await new Promise(r => setTimeout(r, 250));
  }
  throw new Error(`No "${subject}" email to ${email}`);
}

module.exports = { PORTAL, API, people, signIn, newEmail, emailsTo, api, run, KEY, CENTRE, waitForSubject };
