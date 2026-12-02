using EcordiaAssess.Core;
using EcordiaAssess.Data.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace EcordiaAssess.Data;

/// <summary>What a referrer sees (spec 3.4).</summary>
public sealed record ReferralSummary(string Code, string Link, int SignedUp, int InFreePeriod, int Paid, int Rewarded, int Capped, int Held,
    int MonthsEarned, int MonthsUsed, int MonthsToCome, DateTime? NextPaymentUtc, int Cap, int RewardsThisTerm, List<(Referral Referral, string Name)> List);

/// <summary>The free period an assessor would get now, and why not if none.</summary>
public sealed record FreePeriodOffer(int Months, string? WhyNot);

/// <summary>
/// Launch incentives (Peter's "Assessor Marketplace – Launch Incentives", v1, 2 Dec 2026): free periods for new
/// assessors, referral rewards and free bookings for centres. Every value is a setting; the terms that applied when
/// someone qualified are copied onto their rows, so later changes only affect new sign-ups and referrals.
/// </summary>
public sealed class IncentiveService(AssessDb db, IPayments payments, SettingsService settings, Notifier notify, IOptions<SiteOptions> site)
{
    private string Portal => site.Value.PortalUrl.TrimEnd('/');

    // -----------------------------------------------------------------------------------------------------------
    // Free period for new assessors (spec 2)
    // -----------------------------------------------------------------------------------------------------------

    /// <summary>One free period per assessor: none if this email or mobile has had one (the card is checked after paying).</summary>
    public async Task<FreePeriodOffer> FreePeriodForAsync(Assessor a, string email, CancellationToken ct)
    {
        var months = await settings.IntAsync(SettingsService.FreePeriodMonths, 0, ct);
        if (months <= 0) return new FreePeriodOffer(0, null);
        if (a.FreePeriodMonths is not null) return new FreePeriodOffer(0, "You've already had your free period.");
        using var _ = DbScope.Use(DbScope.ForPlatform());
        var mobile = Incentives.NormaliseMobile(a.Mobile);
        var used = await db.FreePeriodClaims.AsNoTracking().AnyAsync(c => c.Email == email || (mobile != null && c.Mobile == mobile), ct);
        return used ? new FreePeriodOffer(0, "A free period has already been given to this email address or mobile number.") : new FreePeriodOffer(months, null);
    }

    /// <summary>After paying: record the free period, check the card hasn't had one before (if it has, the free period ends now).</summary>
    public async Task FreePeriodStartedAsync(Assessor a, Account account, int months, SubscriptionRead sub, CancellationToken ct)
    {
        using var _ = DbScope.Use(DbScope.ForPlatform());
        a.CardFingerprint = sub.CardFingerprint ?? a.CardFingerprint;
        a.ReferralCode ??= await NewCodeAsync(ct);
        if (months <= 0 || sub.TrialEndUtc is null) return;
        var cardUsed = sub.CardFingerprint is { } fp && await db.FreePeriodClaims.AsNoTracking().AnyAsync(c => c.CardFingerprint == fp && c.AssessorId != a.Id, ct);
        if (cardUsed)
        {
            await payments.SetNextPaymentAsync(a.SubscriptionId!, DateTime.UtcNow, ct);
            Audit.Add(db, "system", "Ecordia Assess", "free_period.refused_card", "assessor", a.Id.ToString());
            await db.SaveChangesAsync(ct);
            await notify.ToAssessorAccountAsync(a.Id, "Your listing has started",
                "<p>This card has already had a free period on Ecordia Assess, so your listing starts now and the first payment has been taken. One free period per assessor.</p>", "/Assessor/Listing", "Your listing", ct);
            return;
        }
        a.FreePeriodMonths = months;
        a.TrialEndsUtc = sub.TrialEndUtc;
        db.FreePeriodClaims.Add(new FreePeriodClaim { Id = Guid.CreateVersion7(), AssessorId = a.Id, Email = account.Email, Mobile = Incentives.NormaliseMobile(a.Mobile), CardFingerprint = sub.CardFingerprint, Months = months, CreatedUtc = DateTime.UtcNow });
        var referral = await db.Referrals.FirstOrDefaultAsync(r => r.ReferredId == a.Id && r.Status == ReferralStatus.SignedUp, ct);
        if (referral is not null) { referral.Status = ReferralStatus.InFreePeriod; referral.UpdatedUtc = DateTime.UtcNow; }
        await db.SaveChangesAsync(ct);
    }

    private async Task<string> NewCodeAsync(CancellationToken ct)
    {
        for (var i = 0; i < 10; i++)
        {
            var code = Incentives.NewReferralCode();
            if (!await db.Assessors.AnyAsync(a => a.ReferralCode == code, ct)) return code;
        }
        throw new InvalidOperationException("Couldn't make a referral code.");
    }

    // -----------------------------------------------------------------------------------------------------------
    // Referrals (spec 3)
    // -----------------------------------------------------------------------------------------------------------

    /// <summary>At sign-up: record who referred them (by link or code). An unknown code is ignored; their own isn't possible.</summary>
    public async Task RecordReferralAsync(Assessor referred, Account account, string? code, string? addedBy, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(code)) return;
        using var _ = DbScope.Use(DbScope.ForPlatform());
        var c = code.Trim().ToUpperInvariant();
        var referrer = await db.Assessors.FirstOrDefaultAsync(a => a.ReferralCode == c, ct);
        if (referrer is null || referrer.Id == referred.Id) return;
        if (await db.Referrals.AnyAsync(r => r.ReferredId == referred.Id, ct)) return;
        var self = referrer.AccountId == account.Id
            || (Incentives.NormaliseMobile(referrer.Mobile) is { } m && m == Incentives.NormaliseMobile(referred.Mobile));
        db.Referrals.Add(new Referral
        {
            Id = Guid.CreateVersion7(), ReferrerId = referrer.Id, ReferredId = referred.Id, Code = c, Manual = addedBy is not null, AddedBy = addedBy,
            Status = self ? ReferralStatus.SelfReferral : referred.FreePeriodMonths is not null ? ReferralStatus.InFreePeriod : ReferralStatus.SignedUp,
            CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow,
        });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Ecordia adds a referral by hand (spec 3.3 decision): if the person has already paid, the reward is worked out now.</summary>
    public async Task AddManualReferralAsync(string referrerEmailOrCode, string referredEmail, string by, CancellationToken ct)
    {
        using var _ = DbScope.Use(DbScope.ForPlatform());
        var key = referrerEmailOrCode.Trim();
        var referrer = await (from a in db.Assessors join acc in db.Accounts on a.AccountId equals acc.Id
                              where a.ReferralCode == key.ToUpper() || acc.Email == key.ToLower() select a).FirstOrDefaultAsync(ct)
            ?? throw ApiProblem.Invalid("No assessor with that email or referral code.");
        var referredEmailNorm = Secrets.NormaliseEmail(referredEmail);
        var referred = await (from a in db.Assessors join acc in db.Accounts on a.AccountId equals acc.Id where acc.Email == referredEmailNorm select new { a, acc }).FirstOrDefaultAsync(ct)
            ?? throw ApiProblem.Invalid("No assessor has signed up with that email.");
        if (await db.Referrals.AnyAsync(r => r.ReferredId == referred.a.Id, ct)) throw ApiProblem.Conflict("That assessor already has a referral recorded.");
        referrer.ReferralCode ??= await NewCodeAsync(ct);
        await db.SaveChangesAsync(ct);
        await RecordReferralAsync(referred.a, referred.acc, referrer.ReferralCode, by, ct);
        Audit.Add(db, "platform", by, "referral.added_by_hand", "assessor", referred.a.Id.ToString(), $"referred by {referrer.DisplayName}");
        await db.SaveChangesAsync(ct);
        if (referred.a.FirstPaidUtc is not null) await FirstPaymentAsync(referred.a.Id, null, ct);
    }

    /// <summary>
    /// The referred assessor has finished their free period and made their first successful payment (spec 3.1): the
    /// referrer earns the reward, unless it's their own account, or the cap for this term is reached (still tracked).
    /// Held if the referrer's subscription has lapsed, and applied when they resubscribe.
    /// </summary>
    public async Task FirstPaymentAsync(Guid referredId, string? invoiceId, CancellationToken ct)
    {
        using var _ = DbScope.Use(DbScope.ForPlatform());
        var r = await db.Referrals.FirstOrDefaultAsync(x => x.ReferredId == referredId && (x.Status == ReferralStatus.SignedUp || x.Status == ReferralStatus.InFreePeriod), ct);
        if (r is null) return;
        var referrer = await db.Assessors.FirstAsync(a => a.Id == r.ReferrerId, ct);
        var referred = await db.Assessors.AsNoTracking().FirstAsync(a => a.Id == referredId, ct);
        r.FirstInvoiceId = invoiceId;
        r.EarnedUtc = DateTime.UtcNow;
        r.UpdatedUtc = DateTime.UtcNow;
        // Self-referrals are matched on mobile, card and payout account too.
        if ((referrer.CardFingerprint is { } fp && fp == referred.CardFingerprint)
            || (referrer.ConnectAccountId is { } acct && acct == referred.ConnectAccountId)
            || (Incentives.NormaliseMobile(referrer.Mobile) is { } m && m == Incentives.NormaliseMobile(referred.Mobile)))
        {
            r.Status = ReferralStatus.SelfReferral;
            await db.SaveChangesAsync(ct);
            return;
        }
        var monthly = referrer.SubscriptionItem == "listing-month";
        r.RewardMonths = await settings.IntAsync(monthly ? SettingsService.ReferralMonthsMonthly : SettingsService.ReferralMonthsYearly, 0, ct);
        var cap = await settings.IntAsync(SettingsService.ReferralCap, 3, ct);
        var termStart = Incentives.TermStart(monthly ? "month" : "year", referrer.TermStartUtc, referrer.FirstPaidUtc, referrer.CreatedUtc, DateTime.UtcNow);
        var thisTerm = await db.Referrals.CountAsync(x => x.ReferrerId == referrer.Id && x.Id != r.Id && x.EarnedUtc >= termStart
            && (x.Status == ReferralStatus.Rewarded || x.Status == ReferralStatus.Held), ct);
        if (r.RewardMonths <= 0 || !Incentives.WithinCap(thisTerm, cap))
        {
            r.Status = ReferralStatus.Capped;
            await db.SaveChangesAsync(ct);
            return;
        }
        await ApplyRewardAsync(referrer, r, referred.DisplayName, ct);
    }

    private static bool Subscribed(Assessor a) => a.SubscriptionId is not null && a.SubscriptionStatus is "active" or "trialing" or "past_due" && !a.CancelAtPeriodEnd;

    private async Task ApplyRewardAsync(Assessor referrer, Referral r, string referredName, CancellationToken ct)
    {
        var months = r.RewardMonths ?? 0;
        var now = DateTime.UtcNow;
        if (Subscribed(referrer) && referrer.PaidUntilUtc is { } until)
        {
            var to = Incentives.Extend(until, months);
            await payments.SetNextPaymentAsync(referrer.SubscriptionId!, to, ct);
            (r.RewardFromUtc, r.RewardToUtc) = (until, to);
            referrer.PaidUntilUtc = to;
            referrer.RenewalReminderForUtc = null;
        }
        else if (referrer.ArrangedUntil is { } arranged && arranged >= DateOnly.FromDateTime(now) && referrer.SubscriptionId is null)
        {
            // Paying Ecordia another way (invoice): the arranged listing is extended instead.
            var from = arranged.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            referrer.ArrangedUntil = arranged.AddMonths(months);
            (r.RewardFromUtc, r.RewardToUtc) = (from, from.AddMonths(months));
        }
        else
        {
            r.Status = ReferralStatus.Held;
            await db.SaveChangesAsync(ct);
            await notify.ToAssessorAccountAsync(referrer.Id, "You've earned free months (held for you)",
                $"<p>{EmailHtml.E(referredName)}, who signed up with your referral link, has made their first payment, so you've earned {months} free month{(months == 1 ? "" : "s")}. Your listing isn't active at the moment, so we'll add them when you subscribe again.</p>",
                "/Assessor/Referrals", "Your referrals", ct);
            return;
        }
        r.Status = ReferralStatus.Rewarded;
        r.RewardAppliedUtc = now;
        r.UpdatedUtc = now;
        Audit.Add(db, "system", "Ecordia Assess", "referral.rewarded", "assessor", referrer.Id.ToString(), $"{months} months, next payment {r.RewardToUtc:yyyy-MM-dd}");
        await db.SaveChangesAsync(ct);
        await notify.ToAssessorAccountAsync(referrer.Id, $"You've earned {months} free month{(months == 1 ? "" : "s")}",
            $"<p>{EmailHtml.E(referredName)}, who signed up with your referral link, has made their first payment. Thank you! We've added {months} free month{(months == 1 ? "" : "s")} to your listing, so your next payment is now on {r.RewardToUtc:d MMMM yyyy}.</p>",
            "/Assessor/Referrals", "Your referrals", ct);
    }

    /// <summary>The referrer subscribes again: rewards held for them are added now.</summary>
    public async Task ApplyHeldAsync(Assessor referrer, CancellationToken ct)
    {
        using var _ = DbScope.Use(DbScope.ForPlatform());
        foreach (var r in await db.Referrals.Where(x => x.ReferrerId == referrer.Id && x.Status == ReferralStatus.Held).OrderBy(x => x.EarnedUtc).ToListAsync(ct))
        {
            var name = await db.Assessors.AsNoTracking().Where(a => a.Id == r.ReferredId).Select(a => a.DisplayName).FirstAsync(ct);
            await ApplyRewardAsync(referrer, r, name, ct);
        }
    }

    /// <summary>
    /// The referred assessor's first payment was refunded or charged back: the reward is withdrawn if its free months
    /// haven't started yet (spec 3.3). Returns false when they had already started.
    /// </summary>
    public async Task<bool> WithdrawAsync(Guid referralId, string why, string by, CancellationToken ct)
    {
        using var _ = DbScope.Use(DbScope.ForPlatform());
        var r = await db.Referrals.FirstOrDefaultAsync(x => x.Id == referralId, ct) ?? throw ApiProblem.NotFound("That referral");
        if (r.Status == ReferralStatus.Held) { r.Status = ReferralStatus.Withdrawn; r.Note = why; await db.SaveChangesAsync(ct); return true; }
        if (r.Status != ReferralStatus.Rewarded) throw ApiProblem.Conflict("Only a reward can be withdrawn.");
        if (r.RewardFromUtc is { } from && from <= DateTime.UtcNow) return false;
        var referrer = await db.Assessors.FirstAsync(a => a.Id == r.ReferrerId, ct);
        var months = r.RewardMonths ?? 0;
        if (referrer.SubscriptionId is not null && referrer.PaidUntilUtc is { } until)
        {
            var back = until.AddMonths(-months);
            await payments.SetNextPaymentAsync(referrer.SubscriptionId, back, ct);
            referrer.PaidUntilUtc = back;
        }
        else if (referrer.ArrangedUntil is { } arranged) referrer.ArrangedUntil = arranged.AddMonths(-months);
        r.Status = ReferralStatus.Withdrawn;
        r.Note = why;
        r.UpdatedUtc = DateTime.UtcNow;
        Audit.Add(db, "platform", by, "referral.withdrawn", "assessor", referrer.Id.ToString(), why);
        await db.SaveChangesAsync(ct);
        await notify.ToAssessorAccountAsync(referrer.Id, "A referral reward has been withdrawn",
            $"<p>The first payment of someone you referred was refunded, so the {months} free month{(months == 1 ? "" : "s")} it earned you have been taken off. Your next payment is on {referrer.PaidUntilUtc ?? referrer.ArrangedUntil?.ToDateTime(TimeOnly.MinValue):d MMMM yyyy}.</p>",
            "/Assessor/Referrals", "Your referrals", ct);
        return true;
    }

    /// <summary>Stripe says a payment was refunded or disputed: withdraw the reward it earned, if any.</summary>
    public async Task PaymentReversedAsync(string invoiceId, CancellationToken ct)
    {
        using var _ = DbScope.Use(DbScope.ForPlatform());
        var r = await db.Referrals.AsNoTracking().FirstOrDefaultAsync(x => x.FirstInvoiceId == invoiceId && (x.Status == ReferralStatus.Rewarded || x.Status == ReferralStatus.Held), ct);
        if (r is not null) await WithdrawAsync(r.Id, "First payment refunded or charged back", "Stripe", ct);
    }

    public async Task<ReferralSummary> SummaryAsync(Assessor a, CancellationToken ct)
    {
        using var _ = DbScope.Use(DbScope.ForPlatform());
        if (a.ReferralCode is null && (a.SubscriptionId is not null || a.ArrangedUntil is not null))
        {
            var tracked = await db.Assessors.FirstAsync(x => x.Id == a.Id, ct);
            tracked.ReferralCode = await NewCodeAsync(ct);
            await db.SaveChangesAsync(ct);
            a.ReferralCode = tracked.ReferralCode;
        }
        var rows = await (from r in db.Referrals.AsNoTracking() join x in db.Assessors.AsNoTracking() on r.ReferredId equals x.Id
                          where r.ReferrerId == a.Id orderby r.CreatedUtc descending select new { r, x.DisplayName }).ToListAsync(ct);
        var list = rows.Select(x => (x.r, x.DisplayName)).ToList();
        var rewarded = list.Where(x => x.r.Status == ReferralStatus.Rewarded).Select(x => x.r).ToList();
        var now = DateTime.UtcNow;
        int MonthsBetween(DateTime from, DateTime to) => Math.Max(0, (to.Year - from.Year) * 12 + to.Month - from.Month);
        var used = rewarded.Sum(r => r.RewardFromUtc is { } f && r.RewardToUtc is { } t ? (now >= t ? r.RewardMonths ?? 0 : now > f ? Math.Min(r.RewardMonths ?? 0, MonthsBetween(f, now)) : 0) : 0);
        var earned = rewarded.Sum(r => r.RewardMonths ?? 0);
        var monthly = a.SubscriptionItem == "listing-month";
        var termStart = Incentives.TermStart(monthly ? "month" : "year", a.TermStartUtc, a.FirstPaidUtc, a.CreatedUtc, now);
        return new ReferralSummary(a.ReferralCode ?? "", a.ReferralCode is null ? "" : $"{Portal}/Join/Assessor?ref={a.ReferralCode}",
            list.Count(x => x.r.Status != ReferralStatus.SelfReferral), list.Count(x => x.r.Status == ReferralStatus.InFreePeriod),
            list.Count(x => x.r.Status is ReferralStatus.Rewarded or ReferralStatus.Capped or ReferralStatus.Held), rewarded.Count,
            list.Count(x => x.r.Status == ReferralStatus.Capped), list.Count(x => x.r.Status == ReferralStatus.Held),
            earned, used, earned - used, a.PaidUntilUtc ?? a.ArrangedUntil?.ToDateTime(TimeOnly.MinValue),
            await settings.IntAsync(SettingsService.ReferralCap, 3, ct),
            list.Count(x => x.r.EarnedUtc >= termStart && x.r.Status is ReferralStatus.Rewarded or ReferralStatus.Held), list);
    }

    // -----------------------------------------------------------------------------------------------------------
    // Free bookings for centres (spec 4)
    // -----------------------------------------------------------------------------------------------------------

    /// <summary>The centre's offer (copied from the settings the first time it's needed) and how many free bookings it has left.</summary>
    public async Task<(int Left, int Offered, DateTime? Until)> FreeBookingsAsync(Guid centreId, Guid? exceptBookingId, CancellationToken ct)
    {
        using var _ = DbScope.Use(DbScope.ForPlatform());
        var c = await db.Centres.FirstAsync(x => x.Id == centreId, ct);
        if (c.FreeBookings is null)
        {
            var launch = DateOnly.TryParse(await db.Settings.Where(s => s.Key == SettingsService.LaunchDate).Select(s => s.Value).FirstOrDefaultAsync(ct), out var l) ? l : (DateOnly?)null;
            c.FreeBookings = await settings.IntAsync(SettingsService.FreeBookings, 0, ct);
            c.FreeBookingsUntil = Incentives.FreeBookingsUntil(launch, c.CreatedUtc, await settings.IntAsync(SettingsService.FreeBookingsDays, 90, ct));
            await db.SaveChangesAsync(ct);
        }
        // A free booking is used once its quote is approved; one refunded or cancelled before work started gives it back.
        string[] using_ = [BookingStatus.Approved, BookingStatus.InProgress, BookingStatus.ChangeRequested, BookingStatus.Submitted, BookingStatus.FixRequested,
            BookingStatus.CancelClaim, BookingStatus.OutcomePending, BookingStatus.Disputed, BookingStatus.Completed];
        var used = await db.Bookings.CountAsync(b => b.CentreId == centreId && b.Id != exceptBookingId && using_.Contains(b.Status)
            && db.Quotes.Any(q => q.BookingId == b.Id && q.Status == "approved" && q.FeeWaived), ct);
        return (Incentives.FreeBookingsLeft(c.FreeBookings, c.FreeBookingsUntil, used, DateTime.UtcNow), c.FreeBookings ?? 0, c.FreeBookingsUntil);
    }
}
