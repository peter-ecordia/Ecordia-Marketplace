# Ecordia Assess

The freelance assessor marketplace from Ecordia: training centres find, book and pay freelance assessors to assess
learner evidence remotely or at in-person observations. Built from Peter's "Ecordia Freelance Assessor Marketplace –
Outline Spec" (Claude Doc https://claude.ai/artifact/Vze7vCTqMufWssmNZihwFX), first phase started 2 December 2026.

It is a separate system from Ecordia, built API-first (spec 10): Ecordia is its first client, and other e-portfolio
systems connect through the same partner API. Learner evidence is never copied here: only ids, titles and the
e-portfolio's own view links.

Same stack and patterns as Ecordiatlas and Ecordiactive: .NET 10, SQL Server with row-level security, EF Core over
hand-written add-only SQL scripts, Razor Pages, Stripe (simulated on a development copy), SendGrid email, xUnit and
Playwright.

## Projects

| Project | What it is |
| --- | --- |
| `src/EcordiaAssess.Core` | Pure rules: money and VAT, the booking fee, quote totals, what's finally charged, working days, who may do what when. |
| `src/EcordiaAssess.Data` | Database (`AssessDb`, RLS scope), services (bookings, assessors, centres, platform, partners), Stripe, email, webhooks, jobs, practice data. |
| `src/EcordiaAssess.Portal` | The website for freelance assessors, centre staff and Ecordia's platform team (http://localhost:5290). Runs the jobs on a development copy. |
| `src/EcordiaAssess.Api` | The partner API (http://localhost:5280, reference at `/docs`) and, on a development copy, the practice e-portfolio at `/dev/portfolio`. |
| `src/EcordiaAssess.Worker` | Runs the jobs on a server. |
| `tests/EcordiaAssess.Core.Tests` | Unit tests for the rules (`dotnet test`). |
| `tests/e2e` | Browser tests for every role, light, dark and phone (`run-browser-tests.cmd`). |

## Running it

1. `powershell -ExecutionPolicy Bypass -File .\update-db.ps1` (creates database `ecordiaassess` and applies `database\*.sql`).
2. `start-dev.cmd` (portal on 5290, API on 5280). Practice data is added the first time.
3. Sign in at http://localhost:5290/SignIn: on a development copy the page lists the practice people, and picking one
   (or typing any address) shows the sign-in link on screen. It is also written to `dev-emails`:

| Address | Who |
| --- | --- |
| centre@assess.test | Sam Patel, admin of Practice Training Centre |
| booker@assess.test | Jo Morgan, booker at Practice Training Centre |
| assessor@assess.test | Alex Rivers: verified, VAT-registered, payouts set up |
| new.assessor@assess.test | Priya Shah: unverified |
| lapsed.assessor@assess.test | Chris Okafor: expired DBS |
| platform@assess.test | Ecordia's platform team |

Stripe is simulated (`/dev/stripe/*` pages) when there's no `Payments:SecretKey`; nothing leaves the machine. The
practice e-portfolio uses the API key `ea_practice_eportfolio_key_for_development_only_0001` and centre id
`practice-centre-1`.

Tests: `dotnet test` (56 unit tests) and `run-browser-tests.cmd` (the browser tests in `tests/e2e`, Scripts 1–10) against a running development copy.

## What's built (phase 1)

- **Assessor sign-up and accounts (spec 2):** anyone signs up with their own email, accepts the terms and data
  processing agreement, pays a monthly or yearly listing by card and appears straight away marked Unverified.
- **Account linking (spec 2):** the assessor makes a 6-digit code, types it into their centre account in the
  e-portfolio, which calls `POST /v1/account-links`. The portal's header and Switch page then show the linked
  accounts; the e-portfolio's `POST /v1/account-links/{id}/launch` signs them straight back into the freelance
  portal. Removing a link never touches the freelance account.
- **Profile (spec 3):** qualifications with certificates, learning aims and standards from the registers, hourly and
  per-assessment rates, mileage, travel time, day and half-day rates, VAT number, capacity and availability, ratings.
- **Verification (spec 4):** the first centre to confirm credentials makes them Verified (the kind of centre and the
  date show), later confirmations are counted, centres report problems, Ecordia suspends the badge or the profile.
- **Booking (spec 5):** search, request with chosen evidence and guidance, quote with each fee and expense on its own
  line (hourly work capped), decline, lapse after the time limit, approve and pay as a card hold (not a charge), quote
  changes that raise the hold.
- **Assessment and payment (spec 6):** time-limited evidence access through signed links (logged, view only, closes
  when the work is submitted), permission to add evidence limited to types, guidance read before starting, decision
  and feedback, actual time and receipts (expenses without one aren't paid), the review window, automatic approval,
  capture of the actual amount (never more than the hold) with Stripe Connect payouts and Ecordia's fee, ratings both
  ways.
- **Disputes and peer review by an independent IQA (spec 11, added 2 Dec 2026):** the automatic rule decides first
  (fix made in time: paid in full; not made: refunded) but waits for a dispute window, with the hold still in place.
  The side it went against can accept it at once or send it to peer review with a statement. An IQA is picked at
  random from those who have opted in, are listed and Verified, hold an IQA qualification and have payouts set up,
  and are independent: never the booking's assessor or anyone the centre has booked; those who assess the same
  standard or aim are preferred. The IQA accepts or declines (declining covers knowing a side), sees the evidence
  through signed view-only links, the work, the fix request and both sides' statements, and decides; their decision
  is final. The side not upheld pays the IQA's fixed fee (plus VAT if the IQA is VAT-registered) by card, straight
  to the IQA; if it can't be taken it's recorded as owed and Ecordia is told. IQAs who don't answer or decide in time
  are replaced at random. Ecordia only watches (Platform › Disputes); the fee and time limits are on Platform ›
  Prices and fees; the API has `/dispute`, `/dispute/statements` and `/outcome/accept`, and webhooks
  `booking.outcome_pending`, `booking.disputed`, `dispute.reviewer_assigned` (give the IQA view-only access),
  `dispute.reviewer_removed` and `dispute.decided`.
- **Launch incentives (Peter's "Assessor Marketplace – Launch Incentives" v1, 2 Dec 2026):**
  - *Free period for new assessors:* the first months free (a Stripe trial; the card is taken at sign-up, nothing
    charged), fully listed meanwhile, a reminder before it ends. One per assessor: matched on email, mobile (now asked
    at sign-up) and the card's fingerprint (a card used before ends the free period at once).
  - *Referral rewards:* each listed assessor has a link and code (Referrals). When someone who signed up through it
    makes their first payment after their free period, the referrer gets free months: the next payment moves back
    (Stripe trial_end), or an invoice payer's arranged listing is extended. Capped per subscription term (resets at
    renewal; every 12 months on a monthly plan), later ones tracked as over the limit. Self-referrals (same mobile,
    card or payout account) don't count. A refund or chargeback withdraws an unstarted reward (Stripe webhook, or by
    hand). A lapsed referrer's reward is held until they resubscribe. Ecordia can add a referral by hand.
  - *Free bookings for centres:* no booking fee on a centre's first jobs within a time limit from the launch date
    (or from when the centre joins, if later); the quote says so and how many are left; a refunded or cancelled job
    gives it back.
  - *Nightly routines for the registers:* Skills England standards and LARS learning aims (with Ofqual regulation
    start dates when LARS doesn't hold them), every night and by hand from Platform › Registers, logged with added,
    changed and withdrawn; a failure keeps the last copy and emails Ecordia. Nothing is removed. Aims are choosable
    once regulated, or with no regulation date once operating; every standard is choosable. Assessors can add
    qualifications not on the register, shown as such to centres. The IQA match for disputes also prefers the same
    sector subject area.
  - All values on Platform › Launch incentives, each change logged with the old and new values; those who already
    qualified keep their terms (copied onto their rows).
- **Favourite assessors (DB 005):** centre staff press Add to favourites on a search card or profile; the list belongs
  to the centre (the whole team sees it, with who added each), only that centre can see it and the assessor isn't told.
  Favourites page, a dashboard card, a Favourites only search filter, and `/v1/centre/favourites` plus
  `favourites=true` / `favourite` on `/v1/assessors` in the partner API. Favourites not taking bookings stay on the list.
- **Revenue (spec 7):** listing subscriptions and the booking fee (higher of a percentage or a minimum, on top of the
  quote, plus VAT).
- **Data protection (spec 8), keeping work on the platform (spec 9):** contact details hidden until a booking is
  confirmed; draft terms page (`/Terms`) listing what the legal text must cover.
- **Partner API (spec 10):** search, bookings, approving quotes, results, signed webhooks (outbox with retries), API
  keys per partner (shown once, hashed), each centre authorising its own connection with a one-off code.
- **Further requirements (spec 11):** cancellations (before start: hold released; after: the assessor claims time so
  far), one chance to put work right (fixed in time: paid in full; not: refunded), automatic invoices (assessor to
  centre, Ecordia to centre), compliance documents with expiry reminders, centre standardisation documents, reports
  for centres (spend, turnaround, assessor performance, CSV for audit) and assessors (earnings, payouts due).
- **Paid-features full set (Peter's standing rule):** listing prices and the booking fee changed any time on
  Platform › Prices and fees (new purchases pay the new price); discount codes (typed or generated, percentage or
  amount, for chosen items, first payment / every payment / first few years, last day, most uses, stop and start,
  never deleted); VAT at 20% shown in every total; read-back from Stripe; renewal care (says it renews, reminder
  before each renewal, stop renewing / renew after all, card and invoices page, emails for bought, failed and ended);
  Ecordia switches a listing on for someone paying another way; everything in Stripe marked `product=ecordia-assess`
  and `client_reference_id` starting `assess-`, and coupons name only this product's own products.

## Decisions I made that Peter should confirm

1. **Name and colour:** "Ecordia Assess" as Peter wrote it, with a placeholder amber accent and an "A" mark until the
   product family sheet gives it a logo and colour.
2. **Addresses:** placeholders `assess.ecordia.co.uk` (portal) and `assess-api.ecordia.co.uk` (API) in
   `appsettings.json`.
3. **Starting figures** (all changeable on Platform › Prices and fees): booking fee 10% or £5; 48 hours to reply;
   3 working days to query; 5 working days to fix or claim. **Listing prices are not set**, so assessors can't pay
   until Peter gives them (development copies use £25 a month / £250 a year).
4. **Card holds last about 7 days** at the card issuer. The jobs place a fresh hold with the saved card every 6 days;
   if the bank refuses, the centre is emailed to pay again. Bookings that run long need this; an alternative is to
   charge up front and refund the difference.
5. **Centre roles:** admins approve and pay, cancel, and manage the team and connections; bookers search, request,
   add guidance, review work and rate.
6. **Asking for a fix** is allowed once per booking, on five quality grounds.
7. **Discount codes** apply to listing subscriptions only, not the booking fee.
8. **Cancelled after starting:** if the assessor doesn't claim within the fix time, the hold is released.
9. **Working days** skip weekends only, not bank holidays yet.
10. **Peer review starting figures:** £25 review fee before VAT; 3 working days to send an outcome to peer review;
    48 hours for an IQA to accept; 5 working days to decide. The IQA's name isn't shown to the two sides. Each side can
    add up to 3 statements. Disputes apply to a fix (made or missed), not to cancellation claims. An assessor who loses
    pays with the card saved with their listing; one paying by invoice has no card, so the fee is recorded as owed.

11. **Launch incentives placeholders** (the spec leaves [X] open): 3 free months, 2 free months per referral on both
    plans (separate settings, as the spec asks to decide), cap 3, 3 free bookings within 90 days, no launch date set
    (so each centre's 90 days start when it joins). Open [DECISION]s built as the spec text says: card up front;
    changes don't affect those who already qualified; a lapsed referrer's reward is held; Ecordia can add a referral
    by hand. The monthly cap resets every 12 months from the first payment.
12. **Register feeds (live since 2 Dec 2026):** Skills England `https://skillsengland.education.gov.uk/api/apprenticeshipstandards`
    (JSON, every version: the latest kept); LARS from its download page (the newest `LearningDelivery_V…_CSV.Zip` link is
    followed, as the file name changes with each version), using RgltnStartDate and OperationalStartDate, else
    EffectiveFrom; Ofqual `Qualifications.csv` fills regulation dates LARS lacks and adds the qualifications LARS doesn't
    list (those not offered in England, such as OCN NI's 610/7339/8 = 61073398) under their number without slashes.
    First run: 924 standards and 146,607 learning aims in about 30 seconds. Development copies add the practice feeds
    (`AlsoUrl`) so the tests keep their cases. The worker has `Registers:Enabled` on.

## Not built yet

| What | Why / next step |
| --- | --- |
| Ecordia's side: Connect screen, booking from chosen evidence, showing results in the portfolio, "Link to my freelance account", the switcher | **[Waiting for Ecordia]** needs an Ecordia patch using this API. |
| Practice IQAs | iqa@assess.test and iqa2@assess.test review disputes on a development copy. |
| Real Stripe test run | Run in Stripe test mode with a key and the webhook (`/stripe/webhook` on the portal), as for Ecordiatlas. |
| Partner charging (share of the booking fee or a flat fee) | Spec 12 decision still to make. |
| Monthly statements for assessors' payouts, IR35 wording, final terms | Legal text to write. |
| Phone app | The portal works on phones; no separate app. |
| Guides | Freshdesk guides when it goes live (guides-go-live). |
