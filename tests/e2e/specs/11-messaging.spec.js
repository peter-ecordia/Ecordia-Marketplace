// @ts-check
// Script 11: messaging between centres and assessors (build plan v3 section 11, DB 006). Centres start conversations
// with an enquiry or a booking request; assessors reply. A centre's inbox is shared by its admins and the bookers
// an admin allows; each message shows who sent it. Read receipts, edits (kept), reports, remove and block, alerts by
// email (with reply by email) and push, away status, export as PDF, and the Messages API.
const fs = require('node:fs');
const { test, expect } = require('@playwright/test');
const { PORTAL, API, KEY, CENTRE, people, signIn, newEmail, emailsTo, api, run } = require('../lib/assess');

test.describe.configure({ mode: 'serial' });

const id = run();
const INBOUND = `${PORTAL}/email/inbound?key=dev-inbound-key-for-development-only`;
const post = (url, form) => fetch(url, { method: 'POST', body: new URLSearchParams(form) }).then(r => r.json());
/** Moves the last hour's messages and alerts 20 minutes back (past the 5-minute wait and the 15-minute gap), then runs the jobs. */
const ageAndRunJobs = async (minutes = 20) => { await post(`${PORTAL}/dev/assess/age-messages`, { minutes: String(minutes) }); await post(`${PORTAL}/dev/assess/run-jobs`, {}); };
const menuMessages = page => page.locator('header').getByRole('link', { name: /^Messages/ });
const assessorId = async name => (await api('GET', `/v1/assessors?q=${encodeURIComponent(name.split(' ')[0])}`)).json.find(a => a.name === name).id;
/** Opens the assessor's conversation with the practice centre (general, unless a booking reference is given). */
async function openFromInbox(page, base, otherName, kind = 'General') {
  await page.goto(base);
  await page.locator('.inbox li', { hasText: otherName }).filter({ hasText: kind }).first().getByRole('link').click();
  await expect(page.locator('h1')).toHaveText(otherName);
}
async function send(page, text) {
  await page.getByLabel(/^Your message/).fill(text);
  await page.getByRole('button', { name: 'Send', exact: true }).click();
  await expect(page.locator('.msg', { hasText: text })).toBeVisible();
}

// A run stopped part way can leave settings changed: put back what the steps expect (Jo may message, alert emails
// include the text, Priya isn't away).
test.beforeAll(async ({ browser }) => {
  const page = await browser.newPage();
  await signIn(page, people.centreAdmin);
  await page.goto('/Centre/Team');
  const allow = page.getByRole('button', { name: 'Let Jo Morgan message' });
  if (await allow.count()) await allow.click();
  await page.goto('/Centre/Settings');
  const include = page.getByRole('button', { name: 'Include message text in alert emails' });
  if (await include.count()) await include.click();
  await signIn(page, people.assessor2);
  await page.goto('/Assessor/Away');
  const back = page.getByRole('button', { name: "I'm not away" });
  if (await back.count()) await back.click();
  await page.close();
});

test('11.1 Practice data: Sam Patel and Alex Rivers already have a conversation, with read receipts', async ({ page }) => {
  await signIn(page, people.centreAdmin);
  await expect(menuMessages(page)).toBeVisible();
  await openFromInbox(page, '/Centre/Messages?show=general', 'Alex Rivers');
  const enquiry = page.locator('.msg', { hasText: 'three adult care learners' });
  await expect(enquiry).toContainText('Enquiry');
  await expect(enquiry).toContainText('You (Sam Patel)');
  await expect(enquiry.locator('.seen')).toContainText('Seen');
  await expect(page.locator('.msg', { hasText: 'I can do all three on one day' })).toContainText('Alex Rivers');
  await expect(enquiry.getByRole('link', { name: 'Turn into a booking request' })).toBeVisible();

  await signIn(page, people.assessor);
  await openFromInbox(page, '/Assessor/Messages', 'Practice Training Centre');
  const reply = page.locator('.msg', { hasText: 'I can do all three on one day' });
  await expect(reply.locator('.seen')).toContainText('Seen by Sam Patel');   // a centre's reader is named
  await expect(page.locator('.msg', { hasText: 'three adult care learners' })).toContainText('Sam Patel · Practice Training Centre');
});

test('11.2 Only staff an admin allows can message: the booker without it has no Messages and the help says why', async ({ page }) => {
  await signIn(page, people.centreAdmin);
  await page.goto('/Centre/Team');
  const jo = page.locator('tr', { hasText: 'Jo Morgan' });
  if (await jo.getByRole('button', { name: 'Stop Jo Morgan messaging' }).count()) {   // a stopped run may have left it off
    await jo.getByRole('button', { name: 'Stop Jo Morgan messaging' }).click();
    await expect(page.locator('.flash.ok')).toContainText('They can no longer see or send your centre\'s messages.');
  }
  await expect(page.locator('tr', { hasText: 'Jo Morgan' })).toContainText('No');

  await signIn(page, people.booker);
  await page.goto('/Centre');
  await expect(menuMessages(page)).toHaveCount(0);
  await expect(page.locator('a.card', { hasText: 'Unread messages' })).toHaveCount(0);
  await page.goto('/Centre/Messages');
  await expect(page).toHaveURL(/\/Centre$/);
  await expect(page.locator('.flash.error')).toContainText('hasn\'t given you messaging');
  await page.goto('/Centre/Search');
  await expect(page.getByLabel('Choose for an enquiry')).toHaveCount(0);
  await page.getByText("Can't find a button?").click();
  await expect(page.getByText(/Choose for an enquiry: your centre's admin hasn't given you messaging/)).toBeVisible();

  await signIn(page, people.centreAdmin);
  await page.goto('/Centre/Team');
  await page.locator('tr', { hasText: 'Jo Morgan' }).getByRole('button', { name: 'Let Jo Morgan message' }).click();
  await expect(page.locator('.flash.ok')).toContainText('They can now see and reply in your centre\'s messages.');
});

test('11.3 Platform staff have no Messages; the terms cover messaging', async ({ page }) => {
  await signIn(page, people.platform);
  await expect(menuMessages(page)).toHaveCount(0);
  await expect(page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: 'Message reports' })).toBeVisible();
  await page.goto('/Terms');
  await expect(page.getByRole('heading', { name: 'Messaging' })).toBeVisible();
  await expect(page.getByText(/agree not to arrange work with each other outside it for \d+ months from their first contact/)).toBeVisible();
  await expect(page.getByText(/Online Safety Act 2023/)).toBeVisible();
});

test('11.4 One enquiry to two assessors from search: each a separate private conversation', async ({ page }) => {
  await signIn(page, people.booker);
  // Each found by name (the practice copy has more than 50 assessors after many runs), then both ticked on one page.
  const ids = [];
  for (const name of ['Priya Shah', 'Chris Okafor']) {
    await page.goto('/Centre/Search?q=' + encodeURIComponent(name));
    const pick = page.locator('.profile-card', { hasText: name }).getByLabel('Choose for an enquiry');
    await pick.check();
    ids.push(await pick.getAttribute('value'));
  }
  await expect(page.getByRole('button', { name: 'Write an enquiry to the chosen assessors' })).toBeVisible();
  await page.goto('/Centre/Enquiry?' + ids.map(i => 'ids=' + i).join('&'));
  await expect(page.getByRole('heading', { name: 'To 2 assessors' })).toBeVisible();
  await page.getByLabel('Your enquiry').fill(`Are you free in January for Level 3 observations? ${id}`);
  await page.getByRole('button', { name: 'Send to 2 assessors' }).click();
  await expect(page.locator('.flash.ok')).toContainText('Enquiry sent to 2 assessors, each as a separate conversation.');
  await expect(page.locator('.flash.ok').getByRole('link', { name: 'See them in Messages' })).toBeVisible();
  for (const name of ['Priya Shah', 'Chris Okafor']) await expect(page.locator('.inbox li', { hasText: name }).first()).toContainText(id);

  // Priya sees it in her inbox with the unread count, from Jo Morgan at the centre, and nothing about Chris.
  await signIn(page, people.assessor2);
  await page.goto('/Assessor');
  await expect(menuMessages(page).locator('.badge')).toBeVisible();
  await page.locator('a.card', { hasText: 'Unread messages' }).click();   // number cards open the items behind them
  await expect(page).toHaveURL(/\/Assessor\/Messages\?show=unread/);
  await openFromInbox(page, '/Assessor/Messages?show=unread', 'Practice Training Centre');
  const enquiry = page.locator('.msg', { hasText: id });
  await expect(enquiry).toContainText('Jo Morgan · Practice Training Centre');
  await expect(enquiry).toContainText('Enquiry');
  await expect(page.getByText('Chris Okafor')).toHaveCount(0);
});

test('11.5 The assessor replies; before a first booking a phone number gets the reminder, and the message still sends', async ({ page }) => {
  await signIn(page, people.assessor2);
  await openFromInbox(page, '/Assessor/Messages', 'Practice Training Centre');
  await send(page, `Yes, January works. Call me on 07700 900456 ${id}`);
  await expect(page.locator('.note.warn')).toContainText('payment protection and the dispute process only apply to bookings made through the marketplace');
  // An assessor can't start conversations: the help says so.
  await page.getByText("Can't find a button?").click();
  await expect(page.getByText(/Start a conversation: only centres start conversations/)).toBeVisible();

  // Jo reads it: Priya then sees "Seen by Jo Morgan".
  await signIn(page, people.booker);
  await openFromInbox(page, '/Centre/Messages', 'Priya Shah');
  await expect(page.locator('.msg', { hasText: `07700 900456 ${id}` })).toContainText('Priya Shah');
  await signIn(page, people.assessor2);
  await openFromInbox(page, '/Assessor/Messages', 'Practice Training Centre');
  await expect(page.locator('.msg', { hasText: `07700 900456 ${id}` }).locator('.seen')).toContainText('Seen by Jo Morgan');
});

test('11.6 Learner data gets a reminder; an edit is marked and the earlier version kept', async ({ page }) => {
  await signIn(page, people.booker);
  await openFromInbox(page, '/Centre/Messages', 'Priya Shah');
  await send(page, `Learner Jane Smith (ULN 1234567890) is first ${id}`);
  await expect(page.locator('.note.warn')).toContainText('learner evidence should be shared through the booking\'s evidence access');
  const mine = page.locator('.msg.mine', { hasText: `Jane Smith (ULN 1234567890) is first ${id}` });
  await mine.locator('summary', { hasText: 'Edit' }).click();
  await mine.getByLabel('Edit your message').fill(`Our first learner is ready ${id}`);
  await mine.getByRole('button', { name: 'Save the edit' }).click();
  await expect(page.locator('.flash.ok')).toContainText('Message edited.');
  const edited = page.locator('.msg.mine', { hasText: `Our first learner is ready ${id}` });
  await expect(edited).toContainText('edited');
  await edited.locator('summary', { hasText: 'Earlier versions (1)' }).click();
  await expect(edited).toContainText('Jane Smith');
  // No delete, and only your own messages can be edited.
  await expect(page.getByRole('button', { name: /Delete/ })).toHaveCount(0);
  await expect(page.locator('.msg.theirs summary', { hasText: 'Edit' })).toHaveCount(0);
});

test('11.7 An unread message is emailed after the wait; a reply by email goes into the conversation, from the right address only', async ({ page }) => {
  await signIn(page, people.booker);
  await openFromInbox(page, '/Centre/Messages', 'Priya Shah');
  const before = emailsTo(people.assessor2).length;
  await send(page, `Can you send your availability? ${id}`);
  await ageAndRunJobs();
  const mail = await newEmail(people.assessor2, before, 15_000, m => m.subject === 'New message from Practice Training Centre');
  expect(mail.text).toContain(`Can you send your availability? ${id}`);   // the centre includes message text
  expect(mail.text).toContain('Reply above this line');
  expect(mail.replyTo).toMatch(/^r-[a-z0-9]{16}@reply\.assess\.test$/);

  // From someone else's address: refused, nothing posted.
  expect((await post(INBOUND, { to: mail.replyTo, from: 'someone@else.test', text: `Not me ${id}` })).result).toBe('wrong sender');
  // From Priya's address: the quoted email is cut off.
  const r = await post(INBOUND, { to: `Ecordia Assess <${mail.replyTo}>`, from: `Priya Shah <${people.assessor2}>`, text: `Mondays and Wednesdays ${id}\n\nOn Wed, 2 Dec 2026, Ecordia Assess wrote:\n> Can you send your availability?` });
  expect(r.result).toBe('posted');
  await page.reload();
  const byEmail = page.locator('.msg', { hasText: `Mondays and Wednesdays ${id}` });
  await expect(byEmail).toContainText('by email');
  await expect(byEmail).not.toContainText('On Wed');
  await expect(page.getByText(`Not me ${id}`)).toHaveCount(0);
});

test('11.8 Alerts: each person chooses how often and quiet hours, read back after saving', async ({ page }) => {
  await signIn(page, people.booker);
  await page.locator('header').getByRole('link', { name: 'Alerts' }).click();
  await page.getByLabel('Email').selectOption('daily');
  await page.getByLabel('Push alerts').selectOption('off');
  await page.getByLabel('From').fill('22:00');
  await page.getByLabel('Until').fill('07:00');
  await page.getByRole('button', { name: 'Save alerts' }).click();
  await expect(page.locator('.flash.ok')).toContainText('Alerts saved.');
  await expect(page.locator('.flash.ok').getByRole('link', { name: 'Open your messages' })).toBeVisible();
  await expect(page.getByLabel('Email')).toHaveValue('daily');
  await expect(page.getByLabel('Push alerts')).toHaveValue('off');
  await expect(page.getByLabel('From')).toHaveValue('22:00');
  // Only one of quiet hours: refused on the same page.
  await page.getByLabel('Until').fill('');
  await page.getByRole('button', { name: 'Save alerts' }).click();
  await expect(page.locator('.flash.error')).toContainText('Give quiet hours a start and an end');
  // Back to the defaults for the other scripts.
  await page.getByLabel('Email').selectOption('instant');
  await page.getByLabel('Push alerts').selectOption('instant');
  await page.getByLabel('From').fill('');
  await page.getByLabel('Until').fill('');
  await page.getByRole('button', { name: 'Save alerts' }).click();
  await expect(page.locator('.flash.ok')).toContainText('Alerts saved.');
  await expect(page.getByText('Whether alert emails include the message text is a centre setting')).toBeVisible();
});

test('11.9 Alert email text: only an admin changes it; with it off the email only says who wrote', async ({ page }) => {
  await signIn(page, people.booker);
  await page.goto('/Centre/Settings#messaging');
  await expect(page.locator('#messaging')).toContainText('Only your centre\'s admins can change this.');

  await signIn(page, people.centreAdmin);
  await page.goto('/Centre/Settings');
  if (await page.getByRole('button', { name: 'Include message text in alert emails' }).count()) {   // a stopped run may have left it off
    await page.getByRole('button', { name: 'Include message text in alert emails' }).click();
  }
  await page.getByRole('button', { name: 'Leave message text out of alert emails' }).click();
  await expect(page.locator('.flash.ok')).toContainText('Alert emails now only say who sent a message.');
  await openFromInbox(page, '/Centre/Messages', 'Priya Shah');
  const before = emailsTo(people.assessor2).length;
  await send(page, `Private text ${id}`);
  await ageAndRunJobs();   // Priya had an email for this conversation in 11.7: at most one every 15 minutes
  const mail = await newEmail(people.assessor2, before, 15_000, m => m.subject === 'New message from Practice Training Centre');
  expect(mail.text).not.toContain(`Private text ${id}`);
  expect(mail.text).toContain('keeps message text out of emails');
  await page.goto('/Centre/Settings');
  await page.getByRole('button', { name: 'Include message text in alert emails' }).click();
  await expect(page.locator('.flash.ok')).toContainText('Alert emails now include the message text.');
});

test('11.10 Report a message: Ecordia sees it in Message reports and warns the sender', async ({ page }) => {
  await signIn(page, people.assessor2);
  await openFromInbox(page, '/Assessor/Messages', 'Practice Training Centre');
  const theirs = page.locator('.msg.theirs', { hasText: `Private text ${id}` });
  await theirs.locator('summary', { hasText: 'Report' }).click();
  await theirs.getByLabel('Abusive').check();
  await theirs.getByLabel('Anything Ecordia should know (optional)').fill(`E2E report ${id}`);
  await theirs.getByRole('button', { name: 'Send the report' }).click();
  await expect(page.locator('.flash.ok')).toContainText('Reported to Ecordia.');
  // Your own messages can't be reported.
  await expect(page.locator('.msg.mine summary', { hasText: 'Report' })).toHaveCount(0);

  await signIn(page, people.platform);
  await page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: 'Message reports' }).click();
  const report = page.locator('section.panel', { hasText: `E2E report ${id}` });
  await expect(report).toContainText('Private text');
  await expect(report).toContainText('Priya Shah (assessor)');
  const before = emailsTo(people.centreAdmin).length;
  await report.getByLabel('Warn the sender by email').check();
  await report.getByLabel('Note for the record').fill('E2E warning');
  await report.getByRole('button', { name: 'Save' }).click();
  await expect(page.locator('.flash.ok')).toContainText('Saved. The report is dealt with.');
  await expect(page.locator('.flash.ok').getByRole('link', { name: 'See it' })).toBeVisible();
  // Sam Patel sent it (the centre admin); the warning goes to the sender.
  await newEmail(people.centreAdmin, before, 15_000, m => m.subject === 'A warning about a message you sent');
});

test('11.11 Away: centres see it, and messages get the automatic reply once', async ({ page }) => {
  await signIn(page, people.assessor2);
  await page.goto('/Assessor/Away');
  const today = new Date().toISOString().slice(0, 10);
  const later = new Date(Date.now() + 7 * 864e5).toISOString().slice(0, 10);
  await page.getByLabel('First day away').fill(today);
  await page.getByLabel('Last day away').fill(later);
  await page.getByLabel('Message for centres (optional)').fill(`On leave this week ${id}`);
  await page.getByRole('button', { name: 'Save away status' }).click();
  await expect(page.locator('.flash.ok')).toContainText('Centres who message you then get your automatic reply.');

  await signIn(page, people.booker);
  await page.goto('/Centre/Search?q=Priya');
  await expect(page.locator('.profile-card', { hasText: 'Priya Shah' })).toContainText('Away until');
  await openFromInbox(page, '/Centre/Messages', 'Priya Shah');
  await expect(page.locator('.note', { hasText: 'is away until' })).toContainText(`On leave this week ${id}`);
  await send(page, `Are you back on Monday? ${id}`);
  await page.reload();
  const auto = page.locator('.msg.system', { hasText: `On leave this week ${id}` });
  await expect(auto).toContainText('Automatic reply');
  await send(page, `One more thing ${id}`);
  await page.reload();
  await expect(page.locator('.msg.system', { hasText: `On leave this week ${id}` })).toHaveCount(1);   // once, not per message

  await signIn(page, people.assessor2);
  await page.goto('/Assessor/Away');
  await page.getByRole('button', { name: "I'm not away" }).click();
  await expect(page.locator('.flash.ok')).toContainText("You're no longer shown as away.");
});

test('11.12 Remove an assessor: read-only both sides, gone from search, the request page says why; restore', async ({ page }) => {
  page.on('dialog', d => d.accept());
  await signIn(page, people.centreAdmin);
  await page.goto('/Centre/Search?q=Chris');
  await page.locator('.profile-card', { hasText: 'Chris Okafor' }).getByRole('link', { name: 'View profile' }).click();
  const profile = page.url().split('#')[0];
  await page.getByRole('button', { name: /^Remove (this assessor|when all bookings close)$/ }).click();
  await expect(page.locator('.flash.ok')).toContainText(/Chris Okafor (is removed|will be removed when all your bookings with them close)/);
  const pending = await page.getByRole('button', { name: "Don't remove after all" }).count() > 0;
  if (!pending) {
    await page.goto('/Centre/Search?q=Chris');
    await expect(page.locator('.profile-card', { hasText: 'Chris Okafor' })).toHaveCount(0);
    await openFromInbox(page, '/Centre/Messages', 'Chris Okafor');
    await expect(page.getByRole('button', { name: 'Send', exact: true })).toHaveCount(0);
    await expect(page.locator('.note')).toContainText(/removed/i);
    await page.goto(profile.replace('/Centre/Assessor/', '/Centre/Request/'));
    await expect(page.locator('.note.warn')).toContainText('Your centre removed this assessor.');

    await signIn(page, people.lapsed);
    await openFromInbox(page, '/Assessor/Messages', 'Practice Training Centre');
    await expect(page.getByRole('button', { name: 'Send', exact: true })).toHaveCount(0);
    await signIn(page, people.centreAdmin);
  }
  await page.goto(profile);
  await page.getByRole('button', { name: /^(Restore this assessor|Don't remove after all)$/ }).click();
  await expect(page.locator('.flash.ok')).toContainText('Chris Okafor is restored.');
});

test('11.13 Block a centre: waits while bookings are open ("when all bookings close"), and can be undone', async ({ page }) => {
  page.on('dialog', d => d.accept());
  await signIn(page, people.assessor);
  await openFromInbox(page, '/Assessor/Messages', 'Practice Training Centre');
  const block = page.getByRole('button', { name: /^Block (this centre|when all bookings close)$/ });
  const label = await block.textContent();
  await block.click();
  if (label?.includes('when all bookings close')) {
    await expect(page.locator('.flash.ok')).toContainText('will be blocked when all your bookings with them close');
    await expect(page.locator('.chip', { hasText: 'Will be blocked when all bookings close' })).toBeVisible();
    await expect(page.getByRole('button', { name: 'Send', exact: true })).toBeVisible();   // still open meanwhile
    await page.getByRole('button', { name: "Don't block after all" }).click();
  } else {
    await expect(page.locator('.flash.ok')).toContainText('is blocked');
    await page.getByRole('button', { name: 'Unblock this centre' }).click();
  }
  await expect(page.locator('.flash.ok')).toContainText('is unblocked');
});

test('11.14 Export a conversation as a PDF', async ({ page }) => {
  await signIn(page, people.booker);
  await openFromInbox(page, '/Centre/Messages', 'Priya Shah');
  const [download] = await Promise.all([page.waitForEvent('download'), page.getByRole('link', { name: 'Export as PDF' }).click()]);
  expect(download.suggestedFilename()).toMatch(/\.pdf$/);
  const bytes = fs.readFileSync(await download.path() ?? '');
  expect(bytes.subarray(0, 5).toString()).toBe('%PDF-');
});

test('11.15 Turn an enquiry into a booking request: the details come with it, and the booking gets its own thread', async ({ page }) => {
  await signIn(page, people.booker);
  await openFromInbox(page, '/Centre/Messages', 'Priya Shah');
  await page.locator('.msg', { hasText: `Are you free in January for Level 3 observations? ${id}` }).getByRole('link', { name: 'Turn into a booking request' }).click();
  await expect(page.getByText('The details below come from your enquiry.')).toBeVisible();
  await expect(page.locator('textarea[name="Input.Details"]')).toHaveValue(new RegExp(`Are you free in January.*${id}`));
  await page.locator('input[name="Input.Title"]').fill(`From an enquiry ${id}`);
  await page.locator('input[name="Input.Evidence[0].Title"]').fill('Observation record');
  await page.locator('input[name="Input.Evidence[0].ViewUrl"]').fill('http://localhost:5280/dev/portfolio/evidence/ev-101');
  await page.getByRole('button', { name: 'Send request' }).click();
  await expect(page.getByText(/Request AS-\w+ sent/)).toBeVisible();
  await page.locator('.head').getByRole('link', { name: /^Messages/ }).click();
  await expect(page.locator('h1')).toHaveText('Priya Shah');
  await expect(page.getByText(/^Booking AS-\w+: From an enquiry/)).toBeVisible();
  await expect(page.locator('.msg.event', { hasText: 'asked for a quote' })).toBeVisible();   // booking steps in the thread
  await send(page, `About the booking ${id}`);
  await page.getByRole('link', { name: 'General messages' }).click();
  await expect(page.locator('.msg', { hasText: `About the booking ${id}` })).toHaveCount(0);
});

test('11.16 Platform: messaging limits are settings, with sensible ranges', async ({ page }) => {
  await signIn(page, people.platform);
  await page.goto('/Platform/Prices#messaging');
  const s = page.locator('#messaging');
  await expect(s.getByLabel('Most assessors one enquiry can go to')).toHaveValue(/\d+/);
  await s.getByLabel('Minutes the sender has to edit a message').fill('500');
  await s.getByRole('button', { name: 'Save messaging settings' }).click();
  await expect(page.locator('.flash.error')).toContainText('enter a number from 0 to 60');
  await page.goto('/Platform/Prices#messaging');
  await s.getByLabel('Minutes the sender has to edit a message').fill('5');
  await s.getByRole('button', { name: 'Save messaging settings' }).click();
  await expect(page.locator('.flash.ok')).toContainText('Messaging settings saved.');
  await expect(s.getByLabel('Minutes the sender has to edit a message')).toHaveValue('5');
});

test('11.17 Messages API: inbox, send as a named staff member, edit, mark read, enquiries, reports, alerts, blocks', async () => {
  const priya = await assessorId('Priya Shah');
  const inbox = await api('GET', '/v1/conversations?show=general');
  expect(inbox.status).toBe(200);
  const conv = inbox.json.find(c => c.assessor_id === priya);
  expect(conv.kind).toBe('general');

  const thread = await api('GET', `/v1/conversations/${conv.id}/messages`);
  expect(thread.status).toBe(200);
  expect(thread.json.items.some(i => i.type === 'message' && i.kind === 'enquiry')).toBe(true);

  // Writing needs a named staff member who may message.
  expect((await api('POST', `/v1/conversations/${conv.id}/messages`, { body: 'no staff' })).status).toBe(400);
  expect((await api('POST', `/v1/conversations/${conv.id}/messages`, { staff_email: 'nobody@assess.test', body: 'x' })).status).toBe(403);
  const sent = await api('POST', `/v1/conversations/${conv.id}/messages`, { staff_email: people.booker, body: `From the e-portfolio, email me at jo@example.com ${id}`,
    attachments: [{ file_name: 'note.pdf', content_type: 'application/pdf', base64: Buffer.from('%PDF-1.4\n% e2e\n').toString('base64') }] });
  expect(sent.status).toBe(201);
  expect(sent.json.reminders).toContain('off_platform');
  const edit = await api('PATCH', `/v1/messages/${sent.json.id}`, { staff_email: people.booker, body: `From the e-portfolio (edited) ${id}` });
  expect(edit.status).toBe(200);
  expect(edit.json.edited).toBeTruthy();
  expect((await api('PATCH', `/v1/messages/${sent.json.id}`, { staff_email: people.centreAdmin, body: 'not mine' })).status).toBe(403);

  const after = await api('GET', `/v1/conversations/${conv.id}/messages`);
  const m = after.json.items.find(i => i.id === sent.json.id);
  expect(m.sent_via).toBe('api');
  expect(m.sender_name).toBe('Jo Morgan');
  expect(m.edits).toHaveLength(1);
  const file = await fetch(`${API}/v1/attachments/${m.attachments[0].id}`, { headers: { Authorization: `Bearer ${KEY}`, 'Ecordia-Centre': CENTRE } });
  expect(file.status).toBe(200);

  expect((await api('POST', `/v1/conversations/${conv.id}/read`, { staff_email: people.booker })).status).toBe(200);

  // Report one of Priya's messages; a reason other than abuse, threats or illegal content is refused.
  const hers = after.json.items.find(i => i.type === 'message' && i.sender === 'assessor' && i.body.includes(`07700 900456 ${id}`));   // this run's
  expect((await api('POST', `/v1/messages/${hers.id}/reports`, { staff_email: people.booker, reason: 'late', detail: 'x' })).status).toBe(400);
  const rep = await api('POST', `/v1/messages/${hers.id}/reports`, { staff_email: people.booker, reason: 'threatening', detail: `API report ${id}` });
  expect(rep.status).toBe(201);
  expect(rep.json.reason).toBe('threatening');
  // Once per person; your own side's messages can't be reported.
  expect((await api('POST', `/v1/messages/${hers.id}/reports`, { staff_email: people.booker, reason: 'abusive' })).status).toBe(409);
  expect((await api('POST', `/v1/messages/${sent.json.id}/reports`, { staff_email: people.centreAdmin, reason: 'abusive' })).status).toBe(409);

  const prefs = await api('PUT', `/v1/notification-preferences?staffEmail=${encodeURIComponent(people.booker)}`, { email: 'hourly', push: 'off', quiet_from: '21:00', quiet_until: '07:30' });
  expect(prefs.status).toBe(204);
  const read = await api('GET', `/v1/notification-preferences?staffEmail=${encodeURIComponent(people.booker)}`);
  expect(read.json).toMatchObject({ email: 'hourly', push: 'off', quiet_from: '21:00', quiet_until: '07:30' });
  await api('PUT', `/v1/notification-preferences?staffEmail=${encodeURIComponent(people.booker)}`, { email: 'instant', push: 'instant' });

  const chris = await assessorId('Chris Okafor');
  const enq = await api('POST', '/v1/enquiries', { staff_email: people.booker, assessor_ids: [chris], body: `API enquiry ${id}` });
  expect(enq.status).toBe(201);
  expect(enq.json[0].assessor_id).toBe(chris);
  expect((await api('POST', '/v1/enquiries', { staff_email: people.booker, assessor_ids: [], body: 'x' })).status).toBe(400);

  // Search says whether an assessor is away and how quickly they reply (null until there are enough replies).
  const search = await api('GET', '/v1/assessors?q=Priya');
  expect(search.json[0]).toHaveProperty('away');
  expect(search.json[0]).toHaveProperty('reply_time');

  const block = await api('PUT', `/v1/blocks/${chris}?staffEmail=${encodeURIComponent(people.centreAdmin)}`);
  expect(block.status).toBe(200);
  expect(['active', 'pending']).toContain(block.json.status);
  expect((await api('DELETE', `/v1/blocks/${chris}?staffEmail=${encodeURIComponent(people.centreAdmin)}`)).status).toBe(204);

  // Without the centre header the inbox isn't available.
  expect((await api('GET', '/v1/conversations', undefined, { centre: null })).status).toBeGreaterThanOrEqual(400);
});

test('11.18 Messages API live: a WebSocket says when a message arrives', async () => {
  const priya = await assessorId('Priya Shah');
  const conv = (await api('GET', '/v1/conversations?show=general')).json.find(c => c.assessor_id === priya);
  const frames = [];
  const ws = new WebSocket(`${API.replace('http', 'ws')}/v1/live`, { headers: { Authorization: `Bearer ${KEY}`, 'Ecordia-Centre': CENTRE } });
  ws.addEventListener('message', e => frames.push(JSON.parse(String(e.data))));
  await expect.poll(() => frames.length, { timeout: 10_000 }).toBeGreaterThan(0);
  const first = frames[0].seq;
  await api('POST', `/v1/conversations/${conv.id}/messages`, { staff_email: people.booker, body: `Live ${id}` });
  await expect.poll(() => frames.at(-1)?.seq ?? 0, { timeout: 10_000 }).toBeGreaterThan(first);
  ws.close();
});

test('11.19 Webhooks: message events reach the connected e-portfolio, signed', async () => {
  await post(`${PORTAL}/dev/assess/run-jobs`, {});
  await expect.poll(async () => {
    const got = await fetch(`${API}/dev/portfolio/webhooks.json`).then(r => r.json());
    return ['message.created', 'message.edited', 'message.read'].filter(t => got.some(e => e.type === t && e.signed));
  }, { timeout: 30_000 }).toEqual(['message.created', 'message.edited', 'message.read']);
});
