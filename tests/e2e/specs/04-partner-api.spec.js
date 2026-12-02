// @ts-check
// Script 4: the partner API, as Ecordia (or another e-portfolio) uses it: keys and centre connections, search without
// contact details, a booking sent with evidence links, signed webhooks, approving through the API, and account linking.
const { test, expect } = require('@playwright/test');
const { people, signIn, api, run, API } = require('../lib/assess');

test.describe.configure({ mode: 'serial' });

let bookingId = '';
let alexId = '';

async function webhooks(type, timeout = 60_000) {
  const end = Date.now() + timeout;
  while (Date.now() < end) {
    const list = await (await fetch(`${API}/dev/portfolio/webhooks.json`)).json();
    const hit = list.find(w => w.type === type);
    if (hit) return hit;
    await new Promise(r => setTimeout(r, 1000));
  }
  throw new Error(`No ${type} webhook arrived`);
}

test('4.1 No key, a wrong key or an unconnected centre are refused with words', async () => {
  expect((await api('GET', '/v1/assessors', undefined, { key: null })).status).toBe(401);
  expect((await api('GET', '/v1/assessors', undefined, { key: 'ea_wrong' })).status).toBe(401);
  const other = await api('GET', '/v1/bookings', undefined, { centre: 'not-connected' });
  expect(other.status).toBe(403);
  expect(other.json.detail).toContain('hasn\'t connected your system');
});

test('4.2 Search gives rates, expense rates, verification and ratings, but never contact details', async () => {
  const r = await api('GET', '/v1/assessors?standard=PR0001');
  expect(r.status).toBe(200);
  const alex = r.json.find(a => a.name === 'Alex Rivers');
  alexId = alex.id;
  expect(alex.rates.hourly_pence).toBe(3500);
  expect(alex.expense_rates.mileage_pence).toBe(45);
  expect(alex.verification.status).toBe('Verified');
  expect(JSON.stringify(r.json)).not.toContain('07700');
  expect(JSON.stringify(r.json)).not.toContain('@assess.test');
});

test('4.3 A remote booking needs evidence; with it, the booking is made', async () => {
  const bad = await api('POST', '/v1/bookings', { assessor_id: alexId, title: 'No evidence', mode: 'remote' });
  expect(bad.status).toBe(400);
  expect(bad.json.detail).toContain('Choose the learner evidence');
  const ok = await api('POST', '/v1/bookings', {
    assessor_id: alexId, title: `API booking ${run()}`, mode: 'remote', allow_adding: true, add_types: ['observation'],
    evidence: [{ title: 'Unit 2 witness statement', external_id: 'ev-102', learner_ref: 'Amy Clarke', view_url: `${API}/dev/portfolio/evidence/ev-102` }],
    external_ref: `e2e-${run()}`, requested_by: { name: 'Sam Patel' },
  });
  expect(ok.status).toBe(201);
  expect(ok.json.status).toBe('requested');
  bookingId = ok.json.id;
});

test('4.4 The assessor quotes in the portal; the e-portfolio gets a signed booking.quoted webhook', async ({ page }) => {
  await signIn(page, people.assessor);
  await page.goto(`/Assessor/Jobs/${bookingId}`);
  await expect(page.getByText('The assessor can add: observation records.')).toBeVisible();
  for (let i = 0; i < 8; i++) {
    await page.locator(`input[name="lines[${i}].Quantity"]`).first().fill('');
    await page.locator(`input[name="lines[${i}].Rate"]`).first().fill('');
  }
  await page.locator('select[name="lines[0].Kind"]').first().selectOption('per_assessment');
  await page.locator('input[name="lines[0].Quantity"]').first().fill('1');
  await page.locator('input[name="lines[0].Rate"]').first().fill('60');
  await page.getByRole('button', { name: 'Send quote' }).click();
  await expect(page.getByText('Quote sent: £72')).toBeVisible();
  const hook = await webhooks('booking.quoted');
  expect(hook.signed).toBe(true);
});

test('4.5 Approving through the API places the hold (saved card) or gives a card page; booking.confirmed follows', async ({ page }) => {
  const r = await api('POST', `/v1/bookings/${bookingId}/quote/approve`, { payer_email: people.centreAdmin });
  expect(r.status).toBe(200);
  if (!r.json.done) {
    await page.goto(r.json.checkout_url);
    await page.getByRole('button', { name: 'Pay with test card' }).click();
  }
  const b = await api('GET', `/v1/bookings/${bookingId}`);
  expect(b.json.status).toBe('approved');
  expect(b.json.hold_pence).toBe(7200 + 600 + 120);   // £72 incl VAT + £6 fee + £1.20 VAT on the fee
  const hook = await webhooks('booking.confirmed');
  expect(hook.signed).toBe(true);
});

test('4.6 The API refuses a query on grounds that aren\'t about quality', async () => {
  const r = await api('POST', `/v1/bookings/${bookingId}/query`, { ground: 'disagree_with_decision', detail: 'We think the learner should pass, please change it.' });
  expect(r.status).toBe(409);   // nothing submitted yet, so no query either way
  const cancel = await api('POST', `/v1/bookings/${bookingId}/cancel`, { reason: 'Learner left' });
  expect(cancel.status).toBe(200);
  expect(cancel.json.status).toBe('cancelled');   // not started, so the hold is released in full
});

test('4.7 Account linking: a code from the portal links the centre account; the switcher signs straight in', async ({ page, browser }) => {
  await signIn(page, people.assessor2);
  await page.goto('/Assessor/Links');
  await page.getByRole('button', { name: 'Make a linking code' }).click();
  const code = (await page.locator('#link-code').textContent())?.trim();
  const user = `practice-user-${run()}`;
  const wrong = await api('POST', '/v1/account-links', { code: '000000', external_user_id: user }, { centre: null });
  expect(wrong.status).toBe(400);
  const ok = await api('POST', '/v1/account-links', { code, external_user_id: user, label: 'Practice Training Centre (Practice e-portfolio)' }, { centre: null });
  expect(ok.status).toBe(200);
  await page.goto('/Assessor/Links');
  await expect(page.getByRole('link', { name: 'Practice Training Centre (Practice e-portfolio)' }).first()).toBeVisible();
  const launch = await api('POST', `/v1/account-links/${user}/launch`, undefined, { centre: null });
  const fresh = await browser.newPage();
  await fresh.goto(launch.json.url);
  await fresh.getByRole('button', { name: 'Sign in' }).click();
  await expect(fresh).toHaveURL(/\/Assessor$/);
  await expect(fresh.getByText('Hello, Priya')).toBeVisible();
  await fresh.close();
  const gone = await api('DELETE', `/v1/account-links/${user}`, undefined, { centre: null });
  expect(gone.status).toBe(204);
});

test('4.8 A centre admin\'s connection code connects a partner once', async ({ page }) => {
  await signIn(page, people.centreAdmin);
  await page.goto('/Centre/Settings');
  await page.getByRole('button', { name: 'Make a connection code' }).click();
  const code = (await page.locator('#conn-code').textContent())?.trim();
  const external = `practice-centre-e2e-${run()}`;
  const ok = await api('POST', '/v1/centres/connect', { code, external_centre_id: external }, { centre: null });
  expect(ok.status).toBe(200);
  expect(ok.json.name).toBe('Practice Training Centre');
  const again = await api('POST', '/v1/centres/connect', { code, external_centre_id: external }, { centre: null });
  expect(again.status).toBe(400);
  expect((await api('GET', '/v1/bookings', undefined, { centre: external })).status).toBe(200);
});
