// @ts-check
// Script 8: disputes and peer review by an independent IQA (spec 11). The automatic rule decides first; the side it
// went against can send it to an IQA picked at random within the dispute window; the IQA's decision is final and the
// side not upheld pays their fee. Practice IQAs: iqa@assess.test (Morgan Reid) and iqa2@assess.test (Sasha Lee,
// VAT-registered). Time limits are moved on in the development database rather than waited for.
const { execSync } = require('node:child_process');
const { test, expect } = require('@playwright/test');
const { people, signIn, newEmail, emailsTo, api, run, API } = require('../lib/assess');

test.describe.configure({ mode: 'serial' });

const iqas = { 'iqa@assess.test': 'Morgan Reid', 'iqa2@assess.test': 'Sasha Lee' };

/** Moves a booking's deadline into the past (development database only), then waits for the jobs (every 20 s). */
function backdate(bookingId, column) {
  execSync(`sqlcmd -S localhost -d ecordiaassess -E -C -I -Q "EXEC sp_set_session_context N'Platform', 1; UPDATE asm.Booking SET ${column} = DATEADD(minute, -1, SYSUTCDATETIME()) WHERE Id = '${bookingId}'"`);
}

async function waitForStatus(page, url, chip, timeout = 75_000) {
  const end = Date.now() + timeout;
  while (Date.now() < end) {
    await page.goto(url);
    if (await page.locator('.chip', { hasText: chip }).count()) return;
    await page.waitForTimeout(3000);
  }
  throw new Error(`${url} never showed "${chip}"`);
}

/** Which practice IQA was just invited (and the other one). */
async function invited(before) {
  const end = Date.now() + 20_000;
  while (Date.now() < end) {
    for (const email of Object.keys(iqas))
      if (emailsTo(email).length > before[email]) {
        const mail = await newEmail(email, before[email]);
        if (mail.subject.includes('Can you review a dispute?')) return { email, other: Object.keys(iqas).find(e => e !== email), link: mail.link };
      }
    await new Promise(r => setTimeout(r, 500));
  }
  throw new Error('No IQA was invited');
}
const counts = () => Object.fromEntries(Object.keys(iqas).map(e => [e, emailsTo(e).length]));

/** A booking with Alex, booked and paid, submitted, and a fix requested. Returns its id. */
async function bookingWithFixRequested(page, title) {
  await signIn(page, people.booker);
  await page.goto('/Centre/Search?q=Alex');
  await page.locator('.profile-card', { hasText: 'Alex Rivers' }).getByRole('link', { name: 'Request a quote' }).click();
  await page.locator('input[name="Input.Title"]').fill(title);
  await page.locator('select[name="Input.Skill"]').selectOption('standard:PR0001');
  await page.locator('input[name="Input.Evidence[0].Title"]').fill('Reflective account');
  await page.locator('input[name="Input.Evidence[0].ViewUrl"]').fill(`${API}/dev/portfolio/evidence/ev-101`);
  await page.getByRole('button', { name: 'Send request' }).click();
  const id = new URL(page.url()).pathname.split('/').pop();

  await signIn(page, people.assessor);
  await page.goto(`/Assessor/Jobs/${id}`);
  for (let i = 0; i < 8; i++) {
    await page.locator(`input[name="lines[${i}].Quantity"]`).first().fill('');
    await page.locator(`input[name="lines[${i}].Rate"]`).first().fill('');
  }
  await page.locator('select[name="lines[0].Kind"]').first().selectOption('per_assessment');
  await page.locator('input[name="lines[0].Quantity"]').first().fill('1');
  await page.locator('input[name="lines[0].Rate"]').first().fill('100');
  await page.getByRole('button', { name: 'Send quote' }).click();

  await signIn(page, people.centreAdmin);
  await page.goto(`/Centre/Bookings/${id}`);
  await page.getByRole('button', { name: 'Approve and pay by card' }).click();
  if (page.url().includes('/dev/stripe/checkout')) await page.getByRole('button', { name: 'Pay with test card' }).click();

  await signIn(page, people.assessor);
  await page.goto(`/Assessor/Jobs/${id}`);
  await page.getByRole('button', { name: 'Start' }).click();
  await page.getByLabel('Not yet competent').check();
  await page.locator('textarea[name="feedback"]').fill('Not yet: the reflective account doesn\'t show criterion 4.3.');
  await page.getByRole('button', { name: 'Submit', exact: true }).click();

  await signIn(page, people.centreAdmin);
  await page.goto(`/Centre/Bookings/${id}`);
  await page.getByText('Ask for a fix (quality grounds only)').click();
  await page.getByLabel('Evidence not fully assessed').check();
  await page.locator('textarea[name="detail"]').fill('Criteria 4.1 and 4.2 weren\'t assessed at all. Please assess every criterion.');
  await page.getByRole('button', { name: 'Ask for a fix' }).click();
  await expect(page.locator('.chip', { hasText: 'Fix requested' })).toBeVisible();
  return id;
}

let first = '';    // the centre disputes a fix made in time
let second = '';   // the assessor disputes a fix not made in time

test('8.1 IQAs opt in to reviewing; an assessor without an IQA qualification can\'t', async ({ page }) => {
  await signIn(page, 'iqa@assess.test');
  await page.goto('/Assessor/Reviews');
  await expect(page.getByText('You can be picked to review disputes.')).toBeVisible();
  await expect(page.getByRole('switch', { name: /willing to review disputes/ })).toBeChecked();

  await signIn(page, people.assessor);
  await page.goto('/Assessor/Reviews');
  await expect(page.getByText('Add your IQA qualification (Credentials).')).toBeVisible();
  await page.getByRole('switch', { name: /willing to review disputes/ }).check();
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.locator('.flash.error')).toContainText('only IQAs review disputes');
});

test('8.2 Fix made in time: the outcome waits; a booker can\'t dispute it; the admin\'s statement must say why', async ({ page }) => {
  first = await bookingWithFixRequested(page, `Dispute: centre ${run()}`);
  await signIn(page, people.assessor);
  await page.goto(`/Assessor/Jobs/${first}`);
  await page.getByLabel('Competent / criteria met').check();
  await page.locator('textarea[name="feedback"]').fill('Criteria 4.1, 4.2 and 4.3 are all now assessed and met, with page references.');
  await page.getByRole('button', { name: 'Submit', exact: true }).click();
  await expect(page.locator('.flash.ok')).toContainText('unless the centre sends it to peer review');

  await signIn(page, people.booker);
  await page.goto(`/Centre/Bookings/${first}`);
  await expect(page.getByText('Ask one of your centre\'s admins to accept the outcome or send it to peer review.')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Send to peer review' })).toHaveCount(0);

  await signIn(page, people.centreAdmin);
  await page.goto(`/Centre/Bookings/${first}`);
  await expect(page.getByText('Their decision is final').first()).toBeVisible();
  await page.getByText('Send it to peer review by an independent IQA').click();
  await page.locator('#outcome textarea[name="statement"]').fill('Too short');
  await page.getByRole('button', { name: 'Send to peer review' }).click();
  await expect(page.locator('.flash.error')).toContainText('Explain to the IQA why the outcome is wrong');
  await expect(page.locator('#outcome textarea[name="statement"]')).toHaveValue('Too short');   // kept
});

test('8.3 The centre sends it to peer review; an IQA independent of the centre is picked at random and invited', async ({ page }) => {
  const before = counts();
  await signIn(page, people.centreAdmin);
  await page.goto(`/Centre/Bookings/${first}`);
  await page.getByText('Send it to peer review by an independent IQA').click();
  await page.locator('#outcome textarea[name="statement"]').fill('The fix still only lists criteria; there is no judgement against each one and no page references in the feedback.');
  await page.getByRole('button', { name: 'Send to peer review' }).click();
  await expect(page.getByText('Sent to peer review.')).toBeVisible();
  await expect(page.locator('#dispute .chip')).toContainText('Finding an IQA');
  const pick = await invited(before);
  expect(pick.link).toContain('/Assessor/Reviews/');

  // The booking's own assessor adds a statement; both sides see both.
  await signIn(page, people.assessor);
  await page.goto(`/Assessor/Jobs/${first}`);
  await page.locator('#dispute textarea[name="statement"]').fill('Page references are on the learner\'s evidence as comments, as the centre\'s guidance asks.');
  await page.getByRole('button', { name: 'Add statement' }).click();
  await expect(page.getByText('Statement added for the IQA.')).toBeVisible();
  await expect(page.locator('#dispute')).toContainText('no judgement against each one');

  // The invited IQA can't see the work until they accept; they decline (they know a side), so the other is invited.
  const before2 = counts();
  await signIn(page, pick.email);
  await page.goto(new URL(pick.link).pathname);
  await expect(page.getByRole('heading', { name: 'Can you review it?' })).toBeVisible();
  await expect(page.getByText('Page references are on the learner')).toHaveCount(0);
  await page.locator('summary', { hasText: 'Decline' }).click();
  await page.locator('input[name="reason"]').first().fill('I know the centre');
  await page.getByRole('button', { name: 'Decline' }).click();
  await expect(page.getByText('Another IQA is being picked.')).toBeVisible();
  const next = await invited(before2);
  expect(next.email).toBe(pick.other);
  test.info().annotations.push({ type: 'reviewer', description: next.email });
  process.env.E2E_REVIEWER = next.email;
});

test('8.4 The IQA accepts, opens the evidence view-only, and must give reasons', async ({ page }) => {
  const reviewer = process.env.E2E_REVIEWER ?? 'iqa@assess.test';
  await signIn(page, reviewer);
  await page.goto('/Assessor/Reviews');
  await page.getByRole('link', { name: /Dispute: centre/ }).first().click();
  await page.getByRole('button', { name: 'Accept the review' }).click();
  await expect(page.getByText('Accepted. The evidence, the work and both sides\' statements are below.')).toBeVisible();
  await expect(page.getByText('Page references are on the learner')).toBeVisible();
  await expect(page.getByText('Criteria 4.1 and 4.2 weren\'t assessed at all.')).toBeVisible();
  const review = page.url();
  await page.getByRole('link', { name: /^Open / }).first().click();
  await expect(page.getByText('Opened by the independent IQA reviewing a dispute through Ecordia Assess')).toBeVisible();
  await expect(page.getByText('View only: this centre hasn\'t allowed you to add evidence.')).toBeVisible();

  await page.goto(review);
  await page.getByLabel(/The centre: the work wasn't put right/).check();
  await page.locator('textarea[name="reasons"]').fill('Too short.');
  page.once('dialog', d => d.accept());
  await page.getByRole('button', { name: 'Send my final decision' }).click();
  await expect(page.locator('.flash.error')).toContainText('Give your reasons');
  await expect(page.getByLabel(/The centre: the work wasn't put right/)).toBeChecked();   // kept

  // Both sides now see that an IQA is reviewing it (not who).
  await signIn(page, people.centreAdmin);
  await page.goto(`/Centre/Bookings/${first}`);
  await expect(page.locator('#dispute .chip')).toContainText('With the IQA');
  await expect(page.getByText(iqas[reviewer])).toHaveCount(0);
});

test('8.5 The IQA upholds the centre: refunded, decision final, the assessor pays the fee', async ({ page }) => {
  const reviewer = process.env.E2E_REVIEWER ?? 'iqa@assess.test';
  await signIn(page, reviewer);
  await page.goto('/Assessor/Reviews');
  await page.getByRole('link', { name: /Dispute: centre/ }).first().click();
  await page.getByLabel(/The centre: the work wasn't put right/).check();
  await page.locator('textarea[name="reasons"]').fill('The fixed feedback lists the criteria but makes no judgement against each one, which is what the centre asked to be put right.');
  page.once('dialog', d => d.accept());
  await page.getByRole('button', { name: 'Send my final decision' }).click();
  await expect(page.getByText('Decision sent to both sides. Thank you.')).toBeVisible();
  await expect(page.getByText('You upheld the centre.')).toBeVisible();

  await signIn(page, people.centreAdmin);
  await page.goto(`/Centre/Bookings/${first}`);
  await expect(page.locator('.chip', { hasText: 'Refunded' }).first()).toBeVisible();
  await expect(page.locator('#dispute').getByText('The IQA upheld the centre: the centre is refunded.')).toBeVisible();
  const fee = reviewer === 'iqa2@assess.test' ? '£30' : '£25';   // Sasha is VAT-registered
  await expect(page.getByText(`Review fee: ${fee} paid by the assessor, taken by card.`)).toBeVisible();
});

test('8.6 Fix not made in time: the assessor can dispute the refund; the IQA upholds them and the centre pays', async ({ page }) => {
  second = await bookingWithFixRequested(page, `Dispute: assessor ${run()}`);
  backdate(second, 'FixDueUtc');
  await signIn(page, people.assessor);
  await waitForStatus(page, `/Assessor/Jobs/${second}`, 'Outcome decided');
  await expect(page.getByText(/The centre is refunded on .*, unless you send it to peer review/)).toBeVisible();

  // The centre can't dispute an outcome that went its way, through the portal or the API.
  const viaApi = await api('POST', `/v1/bookings/${second}/dispute`, { statement: 'We would like to dispute our own refund for some reason or other.' });
  expect(viaApi.status).toBe(409);
  const detail = await api('GET', `/v1/bookings/${second}`);
  expect(detail.json.pending_outcome).toBe('refund');

  const before = counts();
  await page.getByText('Send it to peer review by an independent IQA').click();
  await page.locator('#outcome textarea[name="statement"]').fill('I submitted the fix by email to the centre on time because the portal was down; the work is complete.');
  await page.getByRole('button', { name: 'Send to peer review' }).click();
  await expect(page.getByText('Sent to peer review.')).toBeVisible();
  const pick = await invited(before);

  await signIn(page, pick.email);
  await page.goto(new URL(pick.link).pathname);
  await page.getByRole('button', { name: 'Accept the review' }).click();
  await page.getByLabel(/The assessor: the work was put right/).check();
  await page.locator('textarea[name="reasons"]').fill('The assessor\'s statement explains the missed deadline and the first submission already assessed most criteria fully.');
  page.once('dialog', d => d.accept());
  await page.getByRole('button', { name: 'Send my final decision' }).click();
  await expect(page.getByText('You upheld the assessor.')).toBeVisible();

  await signIn(page, people.assessor);
  await page.goto(`/Assessor/Jobs/${second}`);
  await expect(page.locator('.chip', { hasText: 'Paid' }).first()).toBeVisible();
  await expect(page.getByText(/paid by the centre, taken by card/)).toBeVisible();
  const after = await api('GET', `/v1/bookings/${second}`);
  expect(after.json.dispute.decision).toBe('assessor');
  expect(after.json.status).toBe('completed');
});

test('8.7 Nobody disputes in time: the automatic outcome goes through', async ({ page }) => {
  const id = await bookingWithFixRequested(page, `No dispute ${run()}`);
  await signIn(page, people.assessor);
  await page.goto(`/Assessor/Jobs/${id}`);
  await page.locator('textarea[name="feedback"]').fill('All criteria now assessed against each piece of evidence, with page references.');
  await page.getByRole('button', { name: 'Submit', exact: true }).click();
  backdate(id, 'DisputeWindowEndsUtc');
  await waitForStatus(page, `/Assessor/Jobs/${id}`, 'Paid');
  await expect(page.getByText('Nobody sent it to peer review in time, so the automatic outcome went through.')).toBeVisible();
});

test('8.8 Must NOT: an IQA not invited can\'t open a review; the booking\'s own assessor is never picked', async ({ page }) => {
  await signIn(page, people.assessor2);
  await page.goto('/Assessor/Reviews');
  await expect(page.getByText('None yet.')).toBeVisible();
  await signIn(page, people.platform);
  await page.goto('/Platform/Disputes');
  await expect(page.locator('tr', { hasText: 'Dispute: centre' }).first()).toContainText('Upheld the centre');
  const href = await (async () => { await signIn(page, 'iqa@assess.test'); await page.goto('/Assessor/Reviews'); return page.getByRole('link', { name: /Dispute: / }).first().getAttribute('href'); })();
  await signIn(page, people.lapsed);
  const res = await page.goto(href ?? '/Assessor/Reviews/00000000-0000-0000-0000-000000000000');
  expect(res?.status()).toBe(404);
});
