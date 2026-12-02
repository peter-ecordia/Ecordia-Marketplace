// @ts-check
// Script 3: a booking from search to payment, through the portal. Booker requests, assessor quotes, centre admin
// approves and pays (a hold), assessor starts and opens the evidence, submits, the centre asks for a fix, the fix is
// paid in full; invoices and ratings.
const { test, expect } = require('@playwright/test');
const { people, signIn, newEmail, emailsTo, run } = require('../lib/assess');

test.describe.configure({ mode: 'serial' });

let bookingUrl = '';
const title = `Unit 4 evidence ${run()}`;
const pdf = name => ({ name, mimeType: 'application/pdf', buffer: Buffer.from('%PDF-1.4\n% test\n') });

test('3.1 A booker searches by standard and sees rates, verification and expired documents', async ({ page }) => {
  await signIn(page, people.booker);
  await page.goto('/Centre/Search');
  await page.getByLabel('Standard or learning aim').selectOption({ label: 'Adult care worker (practice) (PR0001)' });
  await page.getByRole('button', { name: 'Search' }).click();
  const alex = page.locator('.profile-card', { hasText: 'Alex Rivers' });
  await expect(alex).toContainText('Verified');
  await expect(alex).toContainText('£35/hour');
  await expect(page.locator('.profile-card', { hasText: 'Chris Okafor' })).toContainText('1 expired document');
  await expect(page.locator('.profile-card', { hasText: 'Priya Shah' })).toHaveCount(0);   // doesn't assess PR0001
});

test('3.2 Contact details stay hidden before booking; the booker requests a quote with evidence and guidance', async ({ page }) => {
  await signIn(page, people.booker);
  // Chris has never been booked by this centre, so his contact details are hidden.
  await page.goto('/Centre/Search?q=Chris');
  await page.locator('.profile-card', { hasText: 'Chris Okafor' }).getByRole('link', { name: 'View profile' }).click();
  await expect(page.getByText('Contact details show once a booking with this assessor is confirmed')).toBeVisible();
  await expect(page.getByText('07700 900000')).toHaveCount(0);
  await page.goto('/Centre/Search?q=Alex');
  await page.locator('.profile-card', { hasText: 'Alex Rivers' }).getByRole('link', { name: 'Request a quote' }).click();
  const before = emailsTo(people.assessor).length;
  await page.locator('input[name="Input.Title"]').fill(title);
  await page.locator('input[name="Input.Evidence[0].Title"]').fill('Reflective account');
  await page.locator('input[name="Input.Evidence[0].LearnerRef"]').fill('Amy Clarke');
  await page.locator('input[name="Input.Evidence[0].ViewUrl"]').fill('http://localhost:5280/dev/portfolio/evidence/ev-101');
  await page.locator('input[name="Input.Evidence[1].Title"]').fill('Witness statement');
  await page.locator('input[name="Input.Evidence[1].ViewUrl"]').fill('http://localhost:5280/dev/portfolio/evidence/ev-102');
  await page.locator('input[name="doc"]').setInputFiles(pdf('Centre guidance.pdf'));
  await page.getByRole('button', { name: 'Send request' }).click();
  await expect(page.getByText(/Request AS-\w+ sent/)).toBeVisible();
  await expect(page.locator('.chip', { hasText: 'Waiting for a quote' })).toBeVisible();
  bookingUrl = new URL(page.url()).pathname;
  const mail = await newEmail(people.assessor, before);
  expect(mail.subject).toContain('New assessment request');
  expect(mail.link).toContain('/Assessor/Jobs/');
});

test('3.3 The assessor can\'t open evidence before booking, then sends a quote with each expense on its own line', async ({ page }) => {
  await signIn(page, people.assessor);
  const id = bookingUrl.split('/').pop();
  await page.goto(`/Assessor/Jobs/${id}`);
  await expect(page.getByRole('heading', { name: title })).toBeVisible();
  await expect(page.getByRole('link', { name: /^Open / })).toHaveCount(0);
  await expect(page.getByText('The centre\'s contact details show once the booking is confirmed')).toBeVisible();
  // Clear the rows filled from the assessor's rates, then quote 3 hours capped and £8 parking.
  for (let i = 0; i < 8; i++) {
    await page.locator(`input[name="lines[${i}].Quantity"]`).first().fill('');
    await page.locator(`input[name="lines[${i}].Rate"]`).first().fill('');
  }
  await page.locator('select[name="lines[0].Kind"]').first().selectOption('hourly');
  await page.locator('input[name="lines[0].Label"]').first().fill('Assessment time (cap)');
  await page.locator('input[name="lines[0].Quantity"]').first().fill('3');
  await page.locator('input[name="lines[0].Rate"]').first().fill('35');
  await page.locator('select[name="lines[1].Kind"]').first().selectOption('expense');
  await page.locator('input[name="lines[1].Label"]').first().fill('Parking');
  await page.locator('input[name="lines[1].Quantity"]').first().fill('1');
  await page.locator('input[name="lines[1].Rate"]').first().fill('8');
  await page.getByRole('button', { name: 'Send quote' }).click();
  await expect(page.getByText('Quote sent: £135.60')).toBeVisible();   // £113 + VAT (Alex is VAT-registered)
  await expect(page.locator('table.quote')).toContainText('£149.16');   // + 10% booking fee £11.30 + its VAT £2.26
});

test('3.4 A booker sees the quote but not Approve and pay, and the help says why', async ({ page }) => {
  await signIn(page, people.booker);
  await page.goto(bookingUrl);
  await expect(page.locator('.chip', { hasText: 'Quote to approve' })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Approve and pay by card' })).toHaveCount(0);
  await expect(page.getByText('Ask one of your centre\'s admins to approve and pay')).toBeVisible();
  await page.getByText('Can\'t find a button?').click();
  await expect(page.getByText('only your centre\'s admins can do these, because they move money')).toBeVisible();
});

test('3.5 The centre admin approves and pays: a hold, not a charge, and contact details appear', async ({ page }) => {
  await signIn(page, people.centreAdmin);
  await page.goto(bookingUrl);
  await expect(page.getByText('Approving places a hold of £149.16 on your card, not a charge')).toBeVisible();
  await page.getByRole('button', { name: /Approve and pay by card|Approve the change/ }).click();
  if (page.url().includes('/dev/stripe/checkout')) {
    await expect(page.getByText('Hold of £149.16 on your card (a hold, not a charge)')).toBeVisible();
    await page.getByRole('button', { name: 'Pay with test card' }).click();
  }
  await expect(page.locator('.flash.ok')).toContainText(/held on your card|Booked/);
  await expect(page.locator('.chip', { hasText: 'Booked' })).toBeVisible();
  await expect(page.getByText('Held on your card', { exact: true })).toBeVisible();
  await expect(page.getByText('07700 900000')).toBeVisible();
});

test('3.6 The assessor must confirm the guidance to start, then opens evidence through the signed link', async ({ page }) => {
  await signIn(page, people.assessor);
  const id = bookingUrl.split('/').pop();
  await page.goto(`/Assessor/Jobs/${id}`);
  await expect(page.getByRole('link', { name: 'booker@assess.test' })).toBeVisible();   // the person who asked, now the booking is confirmed
  await page.getByRole('button', { name: 'Start' }).click();
  await expect(page.locator('.flash.error')).toContainText('Confirm you\'ve read the centre\'s guidance');
  await page.getByLabel(/I've read the centre's guidance/).check();
  await page.getByRole('button', { name: 'Start' }).click();
  await expect(page.locator('.chip', { hasText: 'In progress' })).toBeVisible();
  await page.getByRole('link', { name: /^Open / }).first().click();
  await expect(page).toHaveURL(/dev\/portfolio\/evidence\/ev-101\?assess_token=/);
  await expect(page.getByText('Opened by the booked assessor through Ecordia Assess')).toBeVisible();
  await expect(page.getByText('this centre hasn\'t allowed you to add evidence')).toBeVisible();
  // The same link without its token is refused.
  await page.goto('http://localhost:5280/dev/portfolio/evidence/ev-101');
  await expect(page.getByText('That link has expired or isn\'t valid')).toBeVisible();
});

test('3.7 The assessor submits: actual hours under the cap, parking with its receipt', async ({ page }) => {
  await signIn(page, people.assessor);
  const id = bookingUrl.split('/').pop();
  await page.goto(`/Assessor/Jobs/${id}`);
  await page.getByLabel('Competent / criteria met').check();
  await page.locator('textarea[name="feedback"]').fill('All criteria for unit 4 are met. The reflective account shows clear person-centred practice.');
  await page.locator('input[name="claims[0].Quantity"]').fill('2.5');
  await page.locator('input[name="claims[1].Quantity"]').fill('1');
  await page.locator('input[name="claims[1].Receipt"]').setInputFiles(pdf('parking.pdf'));
  await page.getByRole('button', { name: 'Submit' }).click();
  await expect(page.locator('.chip', { hasText: 'Work submitted' })).toBeVisible();
  await expect(page.getByText(/charge is approved automatically/).first()).toBeVisible();
  // Evidence closes once the work is submitted.
  await expect(page.getByRole('link', { name: /^Open / })).toHaveCount(0);
});

test('3.8 The centre can ask for a fix only with a quality reason', async ({ page }) => {
  await signIn(page, people.centreAdmin);
  await page.goto(bookingUrl);
  await expect(page.getByText('Competent / criteria met')).toBeVisible();
  await page.getByText('Ask for a fix (quality grounds only)').click();
  await page.locator('textarea[name="detail"]').fill('Please say which criteria each piece of evidence meets.');
  await page.getByRole('button', { name: 'Ask for a fix' }).click();
  await expect(page.locator('.flash.error')).toContainText('Choose the quality reason');
  await expect(page.locator('textarea[name="detail"]')).toHaveValue('Please say which criteria each piece of evidence meets.');   // kept
  await page.getByLabel('Feedback too thin to support the decision').check();
  await page.locator('textarea[name="detail"]').fill('Please say which criteria each piece of evidence meets.');
  await page.getByRole('button', { name: 'Ask for a fix' }).click();
  await expect(page.locator('.chip', { hasText: 'Fix requested' })).toBeVisible();
});

test('3.9 The fix made in time is paid in full: the actual amount, never more than the hold', async ({ page }) => {
  await signIn(page, people.assessor);
  const id = bookingUrl.split('/').pop();
  await page.goto(`/Assessor/Jobs/${id}`);
  await expect(page.getByText('The centre asked for a fix: Feedback too thin')).toBeVisible();
  await page.locator('textarea[name="feedback"]').fill('Criteria 4.1 and 4.2 are met by the reflective account; 4.3 by the witness statement. All met.');
  await page.getByRole('button', { name: 'Submit the fix' }).or(page.getByRole('button', { name: 'Submit' })).first().click();
  await expect(page.locator('.flash.ok')).toContainText('paid in full');
  // The automatic outcome waits for the dispute window; the assessor can't dispute an outcome that went their way.
  await expect(page.locator('.chip', { hasText: 'Outcome decided' }).first()).toBeVisible();
  await expect(page.getByRole('button', { name: 'Send to peer review' })).toHaveCount(0);

  // The centre accepts the outcome rather than waiting: paid now.
  await signIn(page, people.centreAdmin);
  await page.goto(bookingUrl);
  await expect(page.getByText(/The assessor is paid in full on .*, unless you send it to peer review/)).toBeVisible();
  await page.getByRole('button', { name: 'Accept the outcome now' }).click();
  await expect(page.locator('.chip', { hasText: 'Paid' }).first()).toBeVisible();
  // 2.5 h x £35 + £8 = £95.50 + VAT £19.10 = £114.60 to the assessor; fee £9.55 + VAT £1.91.
  await expect(page.getByText('£114.60').first()).toBeVisible();
});

test('3.10 Both sides rate each other, and the invoices add up', async ({ page }) => {
  await signIn(page, people.centreAdmin);
  await page.goto(bookingUrl);
  await expect(page.getByText('Charged', { exact: true })).toBeVisible();
  await expect(page.locator('dl.summary')).toContainText('£126.06');
  await page.getByLabel('5', { exact: true }).check();
  await page.locator('input[name="comment"]').fill('Quick and thorough.');
  await page.getByRole('button', { name: 'Save rating' }).click();
  await expect(page.getByText('Thanks: your rating helps other centres.')).toBeVisible();
  await page.getByRole('link', { name: /^EA-\d+$/ }).first().click();
  await expect(page.getByRole('heading', { name: /Invoice EA-\d+/ })).toBeVisible();
  await expect(page.getByText('VAT number GB123456789')).toBeVisible();
  await expect(page.locator('tr.total')).toContainText('£114.60');

  await signIn(page, people.assessor);
  await page.goto(`/Assessor/Jobs/${bookingUrl.split('/').pop()}`);
  await page.getByLabel('4', { exact: true }).check();
  await page.getByRole('button', { name: 'Save rating' }).click();
  await expect(page.getByText('Thanks for rating the centre.')).toBeVisible();
});

test('3.11 A booker can withdraw a request before it\'s booked; nothing is charged', async ({ page }) => {
  await signIn(page, people.booker);
  await page.goto('/Centre/Search?q=Priya');
  await page.locator('.profile-card', { hasText: 'Priya Shah' }).getByRole('link', { name: 'Request a quote' }).click();
  await page.locator('input[name="Input.Title"]').fill(`Withdraw me ${run()}`);
  await page.locator('input[name="Input.Evidence[0].Title"]').fill('Business admin portfolio');
  await page.getByRole('button', { name: 'Send request' }).click();
  page.once('dialog', d => d.accept());
  await page.getByRole('button', { name: 'Withdraw the request' }).click();
  await expect(page.locator('.chip', { hasText: 'Withdrawn' })).toBeVisible();
});
