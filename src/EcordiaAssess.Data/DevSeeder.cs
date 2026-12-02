using EcordiaAssess.Core;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Data;

/// <summary>
/// Practice data for a development copy (never runs elsewhere): a practice register, a practice centre with an admin
/// and a booker, three assessors (verified; unverified; one with an expired DBS), the practice e-portfolio partner,
/// and prices so the listing can be bought in simulated Stripe. Sign in as any of the addresses below; the link
/// lands in dev-emails.
///   centre@assess.test (centre admin), booker@assess.test (centre booker),
///   assessor@assess.test, new.assessor@assess.test, lapsed.assessor@assess.test, platform@assess.test (platform)
/// </summary>
public static class DevSeeder
{
    public const string PracticeApiKey = "ea_practice_eportfolio_key_for_development_only_0001";
    public const string PracticeWebhookSecret = "whsec_practice_for_development_only";
    public const string PracticeCentreExternalId = "practice-centre-1";

    public static readonly Guid PartnerId = Guid.Parse("0193a000-0000-7000-8000-000000000001");
    public static readonly Guid CentreId = Guid.Parse("0193a000-0000-7000-8000-000000000010");

    public static async Task SeedAsync(AssessDb db, CancellationToken ct = default)
    {
        using var _ = DbScope.Use(DbScope.ForPlatform());
        if (await db.Centres.AnyAsync(ct)) { await AddReviewersAsync(db, ct); return; }
        var now = DateTime.UtcNow;

        (string Kind, string Code, string Title, string Level)[] register =
        [
            ("standard", "PR0001", "Adult care worker (practice)", "2"),
            ("standard", "PR0002", "Lead adult care worker (practice)", "3"),
            ("standard", "PR0003", "Team leader or supervisor (practice)", "3"),
            ("standard", "PR0004", "Customer service practitioner (practice)", "2"),
            ("standard", "PR0005", "Early years educator (practice)", "3"),
            ("standard", "PR0006", "Business administrator (practice)", "3"),
            ("aim", "P0000001", "Certificate in Health and Social Care (practice)", "2"),
            ("aim", "P0000002", "Diploma in Care (practice)", "3"),
            ("aim", "P0000003", "Award in Education and Training (practice)", "3"),
            ("aim", "P0000004", "Certificate in Assessing Vocational Achievement (practice)", "3"),
        ];
        foreach (var r in register) db.Register.Add(new RegisterEntry { Kind = r.Kind, Code = r.Code, Title = r.Title, Level = r.Level });

        foreach (var p in await db.Prices.ToListAsync(ct))
            p.AmountPence ??= p.Interval == "month" ? 2500 : 25000;

        db.Partners.Add(new Partner
        {
            Id = PartnerId, Name = "Practice e-portfolio", WebhookUrl = "http://localhost:5280/dev/portfolio/webhook", WebhookSecret = PracticeWebhookSecret,
            LaunchUrl = "http://localhost:5280/dev/portfolio?user={externalUserId}", DpaAcceptedUtc = now, CreatedUtc = now,
        });
        db.ApiKeys.Add(new ApiKey { Id = Guid.CreateVersion7(), PartnerId = PartnerId, Name = "Practice key", Prefix = PracticeApiKey[..10], KeyHash = Secrets.Hash(PracticeApiKey), CreatedUtc = now });

        var centreAdmin = Acc("centre@assess.test", "Sam", "Patel");
        var booker = Acc("booker@assess.test", "Jo", "Morgan");
        db.Centres.Add(new Centre { Id = CentreId, Name = "Practice Training Centre", Kind = "training_provider", Ukprn = "10000001", Postcode = "LS1 4AP", MarketplaceTermsAcceptedUtc = now, CreatedUtc = now });
        db.CentreUsers.Add(new CentreUser { Id = Guid.CreateVersion7(), CentreId = CentreId, AccountId = centreAdmin.Id, Role = CentreRoles.Admin, Status = "active", CreatedUtc = now });
        db.CentreUsers.Add(new CentreUser { Id = Guid.CreateVersion7(), CentreId = CentreId, AccountId = booker.Id, Role = CentreRoles.Booker, Status = "active", CreatedUtc = now });
        db.CentreConnections.Add(new CentreConnection { Id = Guid.CreateVersion7(), CentreId = CentreId, PartnerId = PartnerId, ExternalCentreId = PracticeCentreExternalId, ConnectedUtc = now, CreatedUtc = now });

        var today = DateOnly.FromDateTime(now);
        var a1 = Assessor(Acc("assessor@assess.test", "Alex", "Rivers"), "Alex Rivers", "Care and early years assessor, 12 years", 3500, 6000, true, true);
        a1.VerifiedUtc = now.AddDays(-40); a1.VerifiedByKind = "college"; a1.VerifiedCount = 3; a1.RatingCount = 4; a1.RatingTotal = 19;
        a1.VatNumber = "GB123456789";
        a1.ArrangedUntil = today.AddYears(1); a1.ArrangedNote = "Practice data";
        Skills(a1, ("standard", "PR0001"), ("standard", "PR0002"), ("standard", "PR0005"), ("aim", "P0000001"), ("aim", "P0000002"));
        Doc(a1, "insurance", "Professional indemnity insurance", today.AddMonths(8));
        Doc(a1, "dbs", "Enhanced DBS, update service", today.AddMonths(14));
        Doc(a1, "cpd", "CPD record 2026", today.AddDays(20));
        Qual(a1, "cava", "Level 3 Certificate in Assessing Vocational Achievement");

        var a2 = Assessor(Acc("new.assessor@assess.test", "Priya", "Shah"), "Priya Shah", "Business admin and customer service assessor", 3000, null, true, false);
        a2.ArrangedUntil = today.AddYears(1); a2.ArrangedNote = "Practice data";
        Skills(a2, ("standard", "PR0004"), ("standard", "PR0006"), ("standard", "PR0003"));
        Qual(a2, "taqa", "TAQA Level 3 assessor award");

        var a3 = Assessor(Acc("lapsed.assessor@assess.test", "Chris", "Okafor"), "Chris Okafor", "Health and social care, observations across Yorkshire", 3200, 5500, true, true);
        a3.ArrangedUntil = today.AddYears(1); a3.ArrangedNote = "Practice data"; a3.VerifiedUtc = now.AddDays(-200); a3.VerifiedByKind = "training_provider"; a3.VerifiedCount = 1;
        Skills(a3, ("standard", "PR0001"), ("aim", "P0000001"));
        Doc(a3, "dbs", "Enhanced DBS", today.AddDays(-12));
        Qual(a3, "a1", "A1 Assess candidate performance");

        await db.SaveChangesAsync(ct);
        await AddReviewersAsync(db, ct);

        Account Acc(string email, string first, string last)
        {
            var a = new Account { Id = Guid.CreateVersion7(), Email = email, FirstName = first, LastName = last, CreatedUtc = now };
            db.Accounts.Add(a);
            return a;
        }

        Assessor Assessor(Account acc, string name, string headline, int hourly, int? perAssessment, bool remote, bool inPerson)
        {
            var a = new Assessor
            {
                Id = Guid.CreateVersion7(), AccountId = acc.Id, DisplayName = name, Headline = headline,
                Bio = $"{name} is a practice assessor for trying Ecordia Assess. Nothing here is real.", Phone = "07700 900000", ContactEmail = acc.Email,
                Postcode = "LS6", TravelMiles = 40, Remote = remote, InPerson = inPerson, HourlyPence = hourly, PerAssessmentPence = perAssessment,
                MileagePence = 45, TravelHourPence = inPerson ? 2000 : null, DayPence = inPerson ? 22000 : null, HalfDayPence = inPerson ? 12000 : null,
                Capacity = 5, Availability = "Weekdays; 2 weeks' notice for observations", Status = AssessorStatus.Listed,
                TermsAcceptedUtc = now, DpaAcceptedUtc = now, ConnectAccountId = "acct_practice_" + acc.Email.Split('@')[0].Replace(".", ""), PayoutsReady = true, CreatedUtc = now,
            };
            db.Assessors.Add(a);
            return a;
        }

        void Skills(Assessor a, params (string Kind, string Code)[] codes)
        {
            foreach (var (k, c) in codes) db.AssessorSkills.Add(new AssessorSkill { AssessorId = a.Id, Kind = k, Code = c });
        }

        void Doc(Assessor a, string kind, string title, DateOnly expires)
        {
            var f = Files.Store(db, new Upload($"{kind}.pdf", "application/pdf", "%PDF-1.4\n% practice document\n"u8.ToArray()), a.Id, null);
            db.ComplianceDocuments.Add(new ComplianceDocument { Id = Guid.CreateVersion7(), AssessorId = a.Id, Kind = kind, Title = title, ExpiresOn = expires, FileId = f.Id, CreatedUtc = now });
        }

        void Qual(Assessor a, string kind, string title)
        {
            var f = Files.Store(db, new Upload("certificate.pdf", "application/pdf", "%PDF-1.4\n% practice certificate\n"u8.ToArray()), a.Id, null);
            db.Qualifications.Add(new Qualification { Id = Guid.CreateVersion7(), AssessorId = a.Id, Kind = kind, Title = title, AwardedOn = today.AddYears(-6), FileId = f.Id, CreatedUtc = now });
        }
    }

    /// <summary>
    /// Practice IQAs who review disputes (2 Dec 2026), added to any development copy that doesn't have them:
    /// iqa@assess.test (Morgan Reid) and iqa2@assess.test (Sasha Lee, VAT-registered). Verified, IQA-qualified, opted
    /// in, payouts set up, and never booked by the practice centre, so they're independent of its bookings.
    /// </summary>
    public static async Task AddReviewersAsync(AssessDb db, CancellationToken ct = default)
    {
        using var _ = DbScope.Use(DbScope.ForPlatform());
        await LaunchIncentivesAsync(db, ct);
        if (await db.Accounts.AnyAsync(a => a.Email == "iqa@assess.test", ct)) return;
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now);
        foreach (var (email, first, last, vat) in new[] { ("iqa@assess.test", "Morgan", "Reid", (string?)null), ("iqa2@assess.test", "Sasha", "Lee", "GB987654321") })
        {
            var acc = new Account { Id = Guid.CreateVersion7(), Email = email, FirstName = first, LastName = last, CreatedUtc = now };
            db.Accounts.Add(acc);
            var a = new Assessor
            {
                Id = Guid.CreateVersion7(), AccountId = acc.Id, DisplayName = $"{first} {last}", Headline = "IQA and assessor, care sector (practice)",
                Bio = "A practice IQA for trying peer review. Nothing here is real.", ContactEmail = email, Postcode = "M1", Remote = true, InPerson = false,
                HourlyPence = 4000, Status = Core.AssessorStatus.Listed, ArrangedUntil = today.AddYears(1), ArrangedNote = "Practice data",
                VerifiedUtc = now.AddDays(-90), VerifiedByKind = "college", VerifiedCount = 2, VatNumber = vat, ReviewsDisputes = true,
                TermsAcceptedUtc = now, DpaAcceptedUtc = now, ConnectAccountId = "acct_practice_" + first.ToLowerInvariant(), PayoutsReady = true,
                StripeCustomerId = "cus_practice_" + first.ToLowerInvariant(), CreatedUtc = now,
            };
            db.Assessors.Add(a);
            db.Qualifications.Add(new Qualification { Id = Guid.CreateVersion7(), AssessorId = a.Id, Kind = "iqa", Title = "Level 4 Award in the Internal Quality Assurance of Assessment Processes and Practice", AwardedOn = today.AddYears(-5), CreatedUtc = now });
            if (await db.Register.AnyAsync(r => r.Kind == "standard" && r.Code == "PR0001", ct)) db.AssessorSkills.Add(new AssessorSkill { AssessorId = a.Id, Kind = "standard", Code = "PR0001" });
        }
        // The practice assessors get a card on file (simulated), so a review fee can be taken from them if they lose.
        foreach (var x in await db.Assessors.Where(x => x.StripeCustomerId == null && x.ArrangedNote == "Practice data").ToListAsync(ct))
            x.StripeCustomerId = "cus_practice_" + x.Id.ToString("N")[..8];
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Launch incentives practice data (2 Dec 2026): the practice centre counts as having used its free bookings, so the
    /// older scripts' amounts include the booking fee (Script 9 tries free bookings with a new centre); the practice
    /// assessors get mobiles; and the test card "fp_repeat_test" has already had a free period, to try the one-per-card rule.
    /// </summary>
    private static async Task LaunchIncentivesAsync(AssessDb db, CancellationToken ct)
    {
        if (await db.Centres.FirstOrDefaultAsync(c => c.Id == CentreId, ct) is { FreeBookings: null } centre)
        {
            centre.FreeBookings = 0;
            centre.FreeBookingsUntil = DateTime.UtcNow;
        }
        var n = 0;
        foreach (var a in await db.Assessors.Where(a => a.Mobile == null && a.ArrangedNote == "Practice data").OrderBy(a => a.CreatedUtc).ToListAsync(ct))
            a.Mobile = $"077009000{++n:00}";
        if (!await db.FreePeriodClaims.AnyAsync(c => c.CardFingerprint == "fp_repeat_test", ct)
            && await db.Assessors.Join(db.Accounts, a => a.AccountId, x => x.Id, (a, x) => new { a.Id, x.Email }).FirstOrDefaultAsync(x => x.Email == "new.assessor@assess.test", ct) is { } priya)
            db.FreePeriodClaims.Add(new FreePeriodClaim { Id = Guid.CreateVersion7(), AssessorId = priya.Id, Email = priya.Email, CardFingerprint = "fp_repeat_test", Months = 3, CreatedUtc = DateTime.UtcNow });
        // Favourites (DB 005): the practice centre starts with Alex Rivers as a favourite, added by Sam Patel. Only once,
        // so a favourite someone removes on purpose doesn't come back.
        if (!await db.CentreFavourites.AnyAsync(ct)
            && await db.Assessors.Join(db.Accounts, a => a.AccountId, x => x.Id, (a, x) => new { a.Id, x.Email }).FirstOrDefaultAsync(x => x.Email == "assessor@assess.test", ct) is { } alex)
            db.CentreFavourites.Add(new CentreFavourite { CentreId = CentreId, AssessorId = alex.Id, AddedByAccountId = await db.Accounts.Where(x => x.Email == "centre@assess.test").Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct), AddedUtc = DateTime.UtcNow });
        await db.SaveChangesAsync(ct);
        await PracticeMessagesAsync(db, ct);
    }

    /// <summary>
    /// Messaging practice data (DB 006, 2 Dec 2026), once, when there are no messages yet: Sam Patel's enquiry to Alex
    /// Rivers in their general thread, Alex's reply and Sam's answer, all seen, so nothing sends an alert.
    /// </summary>
    private static async Task PracticeMessagesAsync(AssessDb db, CancellationToken ct)
    {
        if (await db.Messages.AnyAsync(ct)) return;
        var sam = await db.Accounts.FirstOrDefaultAsync(x => x.Email == "centre@assess.test", ct);
        var alexAcc = await db.Accounts.FirstOrDefaultAsync(x => x.Email == "assessor@assess.test", ct);
        var alex = alexAcc is null ? null : await db.Assessors.FirstOrDefaultAsync(a => a.AccountId == alexAcc.Id, ct);
        if (sam is null || alexAcc is null || alex is null) return;
        var start = DateTime.UtcNow.AddDays(-3);
        var c = await db.Conversations.FirstOrDefaultAsync(x => x.CentreId == CentreId && x.AssessorId == alex.Id && x.Kind == "general", ct);
        if (c is null) db.Conversations.Add(c = new Conversation { Id = Guid.CreateVersion7(), CentreId = CentreId, AssessorId = alex.Id, Kind = "general", OpenedByAccountId = sam.Id, CreatedUtc = start });
        (string Side, string Kind, string Body, int Minutes)[] lines =
        [
            ("centre", "enquiry", "Hello Alex, we have three adult care learners (Level 2) ready for end-point observations in Leeds in the next month. Are you free, and would you do them on one day?", 0),
            ("assessor", "message", "Hi Sam, yes, I can do all three on one day. Any Tuesday or Thursday from the middle of the month suits me. Send a booking request with the evidence and I'll quote.", 95),
            ("centre", "message", "Thanks, we'll send the request this week.", 180),
        ];
        foreach (var (side, kind, body, minutes) in lines)
        {
            var at = start.AddMinutes(minutes);
            var m = new Message { Id = Guid.CreateVersion7(), ConversationId = c.Id, CentreId = CentreId, AssessorId = alex.Id, SenderType = side,
                SenderAccountId = side == "centre" ? sam.Id : alexAcc.Id, SenderName = side == "centre" ? sam.FullName : alex.DisplayName, Kind = kind, Body = body, CreatedUtc = at };
            db.Messages.Add(m);
            var reader = side == "centre" ? alexAcc : sam;
            db.MessageReads.Add(new MessageRead { MessageId = m.Id, AccountId = reader.Id, CentreId = CentreId, AssessorId = alex.Id, Side = side == "centre" ? "assessor" : "centre",
                ReaderName = side == "centre" ? alex.DisplayName : reader.FullName, ReadUtc = at.AddMinutes(30) });
            c.LastMessageUtc = at;
        }
        c.FirstCentreMessageUtc = start;
        c.FirstReplyUtc = start.AddMinutes(95);
        await db.SaveChangesAsync(ct);
    }
}
