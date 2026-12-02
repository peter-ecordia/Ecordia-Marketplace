using EcordiaAssess.Core;
using EcordiaAssess.Data.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace EcordiaAssess.Data;

public sealed record AssessorSignUp(string Email, string FirstName, string LastName, string DisplayName, bool AcceptTerms, bool AcceptDpa, string? Mobile = null, string? ReferralCode = null);

public sealed record ProfileInput(string DisplayName, string? Headline, string? Bio, string? Phone, string? ContactEmail, string? Postcode,
    int? TravelMiles, bool Remote, bool InPerson, int? HourlyPence, int? PerAssessmentPence, int? MileagePence, int? TravelHourPence,
    int? DayPence, int? HalfDayPence, string? VatNumber, int? Capacity, string? Availability);

/// <summary>What the assessor pays today for a listing, shown before they pay (spec: Peter's paid-features rule).</summary>
public sealed record ListingQuote(Price Price, ListingCharge Charge, DiscountCode? Code, string? CodeProblem);

/// <summary>
/// Freelance assessors (spec 2, 3, 11 "Assessor compliance"): sign-up, profile, rates, what they can assess,
/// qualifications and compliance documents, their listing subscription, payouts, and linking their centre accounts.
/// </summary>
public sealed class AssessorService(AssessDb db, IPayments payments, Notifier notify, IOptions<SiteOptions> site, IncentiveService incentives)
{
    private string Portal => site.Value.PortalUrl.TrimEnd('/');

    public async Task<(Account Account, Assessor Assessor)> SignUpAsync(AssessorSignUp s, CancellationToken ct)
    {
        var email = Secrets.NormaliseEmail(s.Email);
        if (string.IsNullOrWhiteSpace(s.FirstName) || string.IsNullOrWhiteSpace(s.LastName)) throw ApiProblem.Invalid("Enter your first and last name.");
        if (!s.AcceptTerms) throw ApiProblem.Invalid("Accept the marketplace terms to sign up.");
        if (!s.AcceptDpa) throw ApiProblem.Invalid("Accept the data processing agreement to sign up: you'll see learners' evidence for the centres you work for.");
        var mobile = Incentives.NormaliseMobile(s.Mobile) ?? throw ApiProblem.Invalid("Enter your UK mobile number, for example 07700 900123.");
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Email == email, ct);
        if (account is null)
        {
            account = new Account { Id = Guid.CreateVersion7(), Email = email, CreatedUtc = DateTime.UtcNow };
            db.Accounts.Add(account);
        }
        account.FirstName = s.FirstName.Trim();
        account.LastName = s.LastName.Trim();
        if (await db.Assessors.AnyAsync(a => a.AccountId == account.Id, ct)) throw ApiProblem.Conflict("There's already a freelance account for that email. Sign in instead.");
        var assessor = new Assessor
        {
            Id = Guid.CreateVersion7(), AccountId = account.Id,
            DisplayName = string.IsNullOrWhiteSpace(s.DisplayName) ? $"{account.FirstName} {account.LastName}" : s.DisplayName.Trim(),
            Status = AssessorStatus.Unpaid, TermsAcceptedUtc = DateTime.UtcNow, DpaAcceptedUtc = DateTime.UtcNow, CreatedUtc = DateTime.UtcNow,
            Mobile = mobile,
        };
        db.Assessors.Add(assessor);
        Audit.Add(db, "assessor", email, "assessor.signed_up", "assessor", assessor.Id.ToString());
        await db.SaveChangesAsync(ct);
        await incentives.RecordReferralAsync(assessor, account, s.ReferralCode, null, ct);
        return (account, assessor);
    }

    public async Task UpdateProfileAsync(Assessor a, ProfileInput p, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(p.DisplayName)) throw ApiProblem.Invalid("Enter the name centres will see.");
        if (!p.Remote && !p.InPerson) throw ApiProblem.Invalid("Choose remote assessment, in-person observations, or both.");
        if (p.HourlyPence is null && p.PerAssessmentPence is null && p.DayPence is null && p.HalfDayPence is null)
            throw ApiProblem.Invalid("Enter an hourly rate, a per-assessment rate, or both.");
        if (p.VatNumber is { Length: > 0 } vat && !System.Text.RegularExpressions.Regex.IsMatch(vat.Replace(" ", ""), "^(GB)?([0-9]{9}|[0-9]{12})$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw ApiProblem.Invalid("Enter a UK VAT number, for example GB123456789, or leave it empty if you're not VAT-registered.");
        a.DisplayName = p.DisplayName.Trim();
        a.Headline = p.Headline?.Trim();
        a.Bio = p.Bio?.Trim();
        a.Phone = p.Phone?.Trim();
        a.ContactEmail = string.IsNullOrWhiteSpace(p.ContactEmail) ? null : Secrets.NormaliseEmail(p.ContactEmail);
        a.Postcode = p.Postcode?.Trim().ToUpperInvariant();
        a.TravelMiles = p.TravelMiles;
        a.Remote = p.Remote;
        a.InPerson = p.InPerson;
        a.HourlyPence = p.HourlyPence;
        a.PerAssessmentPence = p.PerAssessmentPence;
        a.MileagePence = p.MileagePence;
        a.TravelHourPence = p.TravelHourPence;
        a.DayPence = p.DayPence;
        a.HalfDayPence = p.HalfDayPence;
        a.VatNumber = string.IsNullOrWhiteSpace(p.VatNumber) ? null : p.VatNumber.Replace(" ", "").ToUpperInvariant();
        a.Capacity = p.Capacity;
        a.Availability = p.Availability?.Trim();
        await db.SaveChangesAsync(ct);
    }

    public async Task SetSkillsAsync(Assessor a, string kind, IReadOnlyList<string> codes, CancellationToken ct)
    {
        if (kind is not ("aim" or "standard")) throw ApiProblem.Invalid("Choose learning aims or standards.");
        var existing = await db.AssessorSkills.Where(s => s.AssessorId == a.Id && s.Kind == kind).ToListAsync(ct);
        var mine = existing.Select(e => e.Code).ToList();
        // Only what can be chosen now (launch incentives, spec 5), or what they had chosen already.
        var known = await db.Register.Where(r => r.Kind == kind && codes.Contains(r.Code)).Where(RegisterQueries.Selectable(DateOnly.FromDateTime(DateTime.UtcNow), mine)).Select(r => r.Code).ToListAsync(ct);
        db.AssessorSkills.RemoveRange(existing.Where(e => !known.Contains(e.Code)));
        foreach (var code in known.Where(c => existing.All(e => e.Code != c)))
            db.AssessorSkills.Add(new AssessorSkill { AssessorId = a.Id, Kind = kind, Code = code });
        await db.SaveChangesAsync(ct);
    }

    public async Task AddQualificationAsync(Assessor a, string kind, string title, DateOnly? awardedOn, Upload? certificate, CancellationToken ct)
    {
        if (QualificationKinds.All.All(k => k.Key != kind)) throw ApiProblem.Invalid("Choose the kind of qualification.");
        if (string.IsNullOrWhiteSpace(title)) throw ApiProblem.Invalid("Enter the qualification's title.");
        var file = certificate is null ? null : Files.Store(db, certificate, a.Id, null);
        db.Qualifications.Add(new Qualification { Id = Guid.CreateVersion7(), AssessorId = a.Id, Kind = kind, Title = title.Trim(), AwardedOn = awardedOn, FileId = file?.Id, CreatedUtc = DateTime.UtcNow });
        await db.SaveChangesAsync(ct);
    }

    public async Task AddComplianceAsync(Assessor a, string kind, string title, DateOnly? expiresOn, Upload? document, CancellationToken ct)
    {
        if (ComplianceKinds.All.All(k => k.Key != kind)) throw ApiProblem.Invalid("Choose the kind of document.");
        if (document is null) throw ApiProblem.Invalid("Upload the document.");
        if (kind is "insurance" or "dbs" && expiresOn is null) throw ApiProblem.Invalid("Enter when it expires (for a DBS, when you'll renew it or your update service check is due).");
        var file = Files.Store(db, document, a.Id, null);
        db.ComplianceDocuments.Add(new ComplianceDocument
        {
            Id = Guid.CreateVersion7(), AssessorId = a.Id, Kind = kind, Title = string.IsNullOrWhiteSpace(title) ? ComplianceKinds.Label(kind) : title.Trim(),
            ExpiresOn = expiresOn, FileId = file.Id, CreatedUtc = DateTime.UtcNow,
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task RemoveItemAsync(Assessor a, string what, Guid id, CancellationToken ct)
    {
        if (what == "qualification" && await db.Qualifications.FirstOrDefaultAsync(q => q.Id == id && q.AssessorId == a.Id, ct) is { } q) db.Qualifications.Remove(q);
        else if (what == "compliance" && await db.ComplianceDocuments.FirstOrDefaultAsync(d => d.Id == id && d.AssessorId == a.Id, ct) is { } d) db.ComplianceDocuments.Remove(d);
        else throw ApiProblem.NotFound();
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Hide or show themselves in search while their subscription carries on.</summary>
    public async Task SetPausedAsync(Assessor a, bool paused, CancellationToken ct)
    {
        if (a.Status is not (AssessorStatus.Listed or AssessorStatus.Paused)) throw ApiProblem.Conflict("You can hide or show your profile once your listing is paid for.");
        a.Status = paused ? AssessorStatus.Paused : AssessorStatus.Listed;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>A qualification that isn't on the national register: shown as such, and centres check it before booking (spec 5).</summary>
    public async Task AddCustomSkillAsync(Assessor a, string? title, string? awardingBody, string? level, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(title)) throw ApiProblem.Invalid("Enter the qualification's title.");
        if (await db.CustomSkills.CountAsync(s => s.AssessorId == a.Id, ct) >= 30) throw ApiProblem.Conflict("You can add up to 30 qualifications that aren't on the register.");
        db.CustomSkills.Add(new CustomSkill { Id = Guid.CreateVersion7(), AssessorId = a.Id, Title = title.Trim().Length > 300 ? title.Trim()[..300] : title.Trim(), AwardingBody = awardingBody?.Trim(), Level = level?.Trim(), CreatedUtc = DateTime.UtcNow });
        await db.SaveChangesAsync(ct);
    }

    public async Task RemoveCustomSkillAsync(Assessor a, Guid id, CancellationToken ct)
    {
        var s = await db.CustomSkills.FirstOrDefaultAsync(x => x.Id == id && x.AssessorId == a.Id, ct) ?? throw ApiProblem.NotFound("That qualification");
        db.CustomSkills.Remove(s);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>What an IQA still needs before they can be picked to review disputes (empty: ready).</summary>
    public async Task<List<string>> ReviewerGapsAsync(Assessor a, CancellationToken ct)
    {
        var gaps = new List<string>();
        if (!await db.Qualifications.AnyAsync(q => q.AssessorId == a.Id && q.Kind == "iqa", ct)) gaps.Add("Add your IQA qualification (Credentials).");
        if (a.VerifiedUtc is null || a.BadgeSuspendedUtc is not null) gaps.Add("Be Verified by a centre.");
        if (!a.InSearch(DateTime.UtcNow)) gaps.Add("Have a paid listing that's shown in search.");
        if (!a.PayoutsReady) gaps.Add("Set up payouts, so the review fee can be paid to you.");
        return gaps;
    }

    /// <summary>IQAs opt in (or out) of being picked at random to review disputes.</summary>
    public async Task SetReviewingAsync(Assessor a, bool on, CancellationToken ct)
    {
        if (on && !await db.Qualifications.AnyAsync(q => q.AssessorId == a.Id && q.Kind == "iqa", ct))
            throw ApiProblem.Invalid("Add your IQA qualification on Credentials first: only IQAs review disputes.");
        a.ReviewsDisputes = on;
        Audit.Add(db, "assessor", a.Id.ToString(), on ? "reviewer.opted_in" : "reviewer.opted_out", "assessor", a.Id.ToString());
        await db.SaveChangesAsync(ct);
    }

    // -----------------------------------------------------------------------------------------------------------
    // Listing subscription
    // -----------------------------------------------------------------------------------------------------------

    public async Task<ListingQuote> QuoteListingAsync(string item, string? code, CancellationToken ct)
    {
        var price = await db.Prices.AsNoTracking().FirstOrDefaultAsync(p => p.Item == item, ct) ?? throw ApiProblem.NotFound("That price");
        if (price.AmountPence is not { } amount) throw ApiProblem.Conflict("Ecordia hasn't set this price yet. Please try again soon.");
        DiscountCode? found = null;
        string? problem = null;
        if (!string.IsNullOrWhiteSpace(code))
        {
            var c = code.Trim().ToUpperInvariant();
            found = await db.DiscountCodes.AsNoTracking().FirstOrDefaultAsync(d => d.Code == c, ct);
            problem = found is null ? "That code isn't one we know."
                : !found.Active ? "That code has been stopped."
                : found.EndsOn is { } end && end < DateOnly.FromDateTime(DateTime.UtcNow) ? "That code has ended."
                : found.MaxUses is { } max && await db.DiscountUses.CountAsync(u => u.DiscountCodeId == found.Id, ct) >= max ? "That code has been used up."
                : !found.AppliesToItem(item) ? "That code isn't for this option."
                : found.StripePromotionCodeId is null ? "That code isn't ready yet."
                : null;
            if (problem is not null) found = null;
        }
        return new ListingQuote(price, ListingCharge.For(amount, found?.Terms), found, problem);
    }

    public async Task<string> StartListingAsync(Assessor a, Account account, string item, string? code, CancellationToken ct)
    {
        if (a.Status == AssessorStatus.Suspended) throw ApiProblem.Conflict("Your profile is suspended. Speak to Ecordia.");
        if (a.SubscriptionId is not null && a.SubscriptionStatus is "active" or "trialing" or "past_due") throw ApiProblem.Conflict("You already have a listing subscription.");
        if (!payments.Available) throw ApiProblem.Conflict("Card payments aren't available at the moment. Please try again later.");
        var q = await QuoteListingAsync(item, code, ct);
        if (q.CodeProblem is not null) throw ApiProblem.Invalid(q.CodeProblem);
        var price = await db.Prices.FirstAsync(p => p.Item == item, ct);
        if (price.StripePriceId is null || price.StripePriceAmount != price.AmountPence)
        {
            var (productId, priceId) = await payments.EnsurePriceAsync(price.Item, price.Name, price.Interval, price.AmountPence!.Value, price.StripeProductId, ct);
            price.StripeProductId = productId;
            price.StripePriceId = priceId;
            price.StripePriceAmount = price.AmountPence;
        }
        var free = await incentives.FreePeriodForAsync(a, account.Email, ct);
        var start = await payments.StartSubscriptionAsync(new SubscriptionCheckout(a.Id, a.StripeCustomerId, account.Email, price.StripePriceId!, item,
            q.Code?.StripePromotionCodeId, $"{Portal}/Assessor/Listing?handler=Paid&session={{CHECKOUT_SESSION_ID}}", $"{Portal}/Assessor/Listing?cancelled=1",
            free.Months > 0
                ? $"Free for {free.Months} month{(free.Months == 1 ? "" : "s")}: nothing is taken today. Then it renews every {price.Interval} until you stop it. Stop renewing at any time on Your listing."
                : $"Renews every {price.Interval} until you stop it. Stop renewing at any time on Your listing.", free.Months), ct);
        db.PendingCheckouts.Add(new PendingCheckout { Id = Guid.CreateVersion7(), Kind = "subscription", AssessorId = a.Id, Item = item, DiscountCodeId = q.Code?.Id, FreeMonths = free.Months, StripeSessionId = start.SessionId, CreatedUtc = DateTime.UtcNow });
        await db.SaveChangesAsync(ct);
        return start.Url;
    }

    /// <summary>The assessor came back from paying (or Stripe's webhook said so): listed straight away, marked Unverified.</summary>
    public async Task<bool> ConfirmListingAsync(string sessionId, CancellationToken ct)
    {
        var pending = await db.PendingCheckouts.FirstOrDefaultAsync(p => p.StripeSessionId == sessionId && p.Kind == "subscription", ct);
        if (pending is null) return false;
        if (pending.CompletedUtc is not null) return true;
        var read = await payments.ReadCheckoutAsync(sessionId, ct);
        if (!read.Complete || read.SubscriptionId is null) return false;
        var a = await db.Assessors.FirstAsync(x => x.Id == pending.AssessorId, ct);
        pending.CompletedUtc = DateTime.UtcNow;
        a.StripeCustomerId = read.CustomerId;
        a.SubscriptionId = read.SubscriptionId;
        a.SubscriptionItem = pending.Item;
        a.DiscountCodeId = pending.DiscountCodeId;
        if (pending.DiscountCodeId is { } dc)
            db.DiscountUses.Add(new DiscountUse { Id = Guid.CreateVersion7(), DiscountCodeId = dc, AssessorId = a.Id, Item = pending.Item ?? "", OffPence = read.DiscountPence, CreatedUtc = DateTime.UtcNow });
        var sub = await ReadBackAsync(a, ct);
        if (a.Status is AssessorStatus.Unpaid or AssessorStatus.Ended) a.Status = AssessorStatus.Listed;
        Audit.Add(db, "assessor", a.Id.ToString(), "listing.paid", "assessor", a.Id.ToString(), pending.Item);
        await db.SaveChangesAsync(ct);
        var account = await db.Accounts.FirstAsync(x => x.Id == a.AccountId, ct);
        if (sub is not null) await incentives.FreePeriodStartedAsync(a, account, pending.FreeMonths ?? 0, sub, ct);
        await incentives.ApplyHeldAsync(a, ct);
        await notify.ToAssessorAccountAsync(a.Id, "You're listed on Ecordia Assess",
            (a.TrialEndsUtc is { } te ? $"<p>Your free period runs until {te:d MMMM yyyy}; nothing has been taken. We'll remind you before it ends.</p>" : "<p>Thanks for paying.</p>")
            + "<p>You now appear to centres searching for assessors, marked <strong>Unverified</strong> until the first centre checks your credentials.</p><p>Your listing renews automatically until you stop it. You can stop renewing at any time on Your listing. Share your referral link (Referrals) to earn free months.</p>",
            "/Assessor/Listing", "Your listing", ct);
        await notify.ToEcordiaAsync($"New assessor listed: {a.DisplayName}", $"<p>{EmailHtml.E(a.DisplayName)} paid for a listing ({EmailHtml.E(pending.Item)}).</p>", "/Platform/Assessors", ct);
        return true;
    }

    /// <summary>Reads the subscription and its payments back from Stripe (what was paid, codes, renewals, failures, endings).</summary>
    public async Task<SubscriptionRead?> ReadBackAsync(Assessor a, CancellationToken ct)
    {
        if (a.SubscriptionId is null) return null;
        var sub = await payments.ReadSubscriptionAsync(a.SubscriptionId, ct);
        a.CardFingerprint = sub.CardFingerprint ?? a.CardFingerprint;
        a.SubscriptionStatus = sub.Status;
        a.CancelAtPeriodEnd = sub.CancelAtPeriodEnd;
        a.PaidUntilUtc = sub.Status is "active" or "trialing" or "past_due" ? sub.PeriodEndUtc : a.PaidUntilUtc;
        if (sub.Status is "canceled" or "incomplete_expired" or "unpaid" && a.Status is AssessorStatus.Listed or AssessorStatus.Paused && a.ArrangedUntil is null)
            a.Status = AssessorStatus.Ended;
        foreach (var inv in await payments.ReadInvoicesAsync(a.SubscriptionId, ct))
        {
            var status = inv.Status == "paid" ? "paid" : inv.Status is "open" or "uncollectible" ? "failed" : null;
            if (status is null || await db.SubscriptionPayments.AnyAsync(p => p.StripeInvoiceId == inv.Id && p.Status == status, ct)) continue;
            db.SubscriptionPayments.Add(new SubscriptionPayment
            {
                Id = Guid.CreateVersion7(), AssessorId = a.Id, StripeInvoiceId = inv.Id, Item = a.SubscriptionItem, BeforeVatPence = inv.SubtotalPence,
                DiscountPence = inv.DiscountPence, VatPence = inv.TaxPence, TotalPence = inv.TotalPence, Status = status, InvoiceUrl = inv.Url, CreatedUtc = inv.CreatedUtc,
            });
        }
        // Real payments (not the £0 start of a free period): the first earns the referrer their reward; each one starts
        // a new subscription term, which resets the cap on referral rewards.
        var paid = (await payments.ReadInvoicesAsync(a.SubscriptionId, ct)).Where(i => i.Status == "paid" && i.TotalPence > 0).OrderBy(i => i.CreatedUtc).ToList();
        if (paid.Count > 0)
        {
            a.TermStartUtc = paid[^1].CreatedUtc;
            if (a.FirstPaidUtc is null)
            {
                a.FirstPaidUtc = paid[0].CreatedUtc;
                await db.SaveChangesAsync(ct);
                await incentives.FirstPaymentAsync(a.Id, paid[0].Id, ct);
            }
        }
        return sub;
    }

    public async Task SetRenewingAsync(Assessor a, bool renew, CancellationToken ct)
    {
        if (a.SubscriptionId is null) throw ApiProblem.Conflict("You don't have a card subscription.");
        await payments.SetCancelAtPeriodEndAsync(a.SubscriptionId, !renew, ct);
        a.CancelAtPeriodEnd = !renew;
        Audit.Add(db, "assessor", a.Id.ToString(), renew ? "listing.renew_after_all" : "listing.stop_renewing", "assessor", a.Id.ToString());
        await db.SaveChangesAsync(ct);
        await notify.ToAssessorAccountAsync(a.Id, renew ? "Your listing will renew" : "Your listing won't renew",
            renew ? "<p>Your listing will renew as normal.</p>"
                  : $"<p>Your listing won't renew. You stay listed until {a.PaidUntilUtc:d MMMM yyyy}, then you're taken out of search. You can renew after all at any time before then.</p>",
            "/Assessor/Listing", "Your listing", ct);
    }

    public async Task<string> CardAndInvoicesAsync(Assessor a, CancellationToken ct) =>
        a.StripeCustomerId is null ? throw ApiProblem.Conflict("There's no card on file yet.")
            : await payments.CardAndInvoicesUrlAsync(a.StripeCustomerId, $"{Portal}/Assessor/Listing", ct);

    // -----------------------------------------------------------------------------------------------------------
    // Payouts (Stripe Connect)
    // -----------------------------------------------------------------------------------------------------------

    public async Task<string> PayoutSetUpUrlAsync(Assessor a, Account account, CancellationToken ct)
    {
        if (!payments.Available) throw ApiProblem.Conflict("Payouts can't be set up at the moment. Please try again later.");
        if (a.ConnectAccountId is null)
        {
            a.ConnectAccountId = await payments.CreatePayoutAccountAsync(a.Id, account.Email, ct);
            await db.SaveChangesAsync(ct);
        }
        return await payments.PayoutOnboardingUrlAsync(a.ConnectAccountId, $"{Portal}/Assessor/Payouts?refresh=1", $"{Portal}/Assessor/Payouts?handler=Back", ct);
    }

    public async Task RefreshPayoutsAsync(Assessor a, CancellationToken ct)
    {
        if (a.ConnectAccountId is null) return;
        a.PayoutsReady = await payments.PayoutsReadyAsync(a.ConnectAccountId, ct);
        await db.SaveChangesAsync(ct);
    }

    // -----------------------------------------------------------------------------------------------------------
    // Account linking (spec 2): a 6-digit code the assessor types into their centre account in the partner system
    // -----------------------------------------------------------------------------------------------------------

    public async Task<string> NewLinkCodeAsync(Assessor a, CancellationToken ct)
    {
        var code = Secrets.NewCode();
        a.LinkCodeHash = Secrets.Hash(code);
        a.LinkCodeExpiresUtc = DateTime.UtcNow.AddMinutes(15);
        await db.SaveChangesAsync(ct);
        return code;
    }

    public async Task RemoveLinkAsync(Assessor a, Guid linkId, CancellationToken ct)
    {
        var link = await db.AccountLinks.FirstOrDefaultAsync(l => l.Id == linkId && l.AssessorId == a.Id && l.RemovedUtc == null, ct) ?? throw ApiProblem.NotFound("That linked account");
        link.RemovedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }
}
