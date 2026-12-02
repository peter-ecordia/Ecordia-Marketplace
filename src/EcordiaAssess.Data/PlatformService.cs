using EcordiaAssess.Core;
using EcordiaAssess.Data.Payments;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Data;

public sealed record DiscountInput(string? Code, string? Description, decimal? PercentOff, int? AmountOffPence, IReadOnlyList<string> AppliesTo,
    string Duration, int? Years, DateOnly? EndsOn, int? MaxUses);

/// <summary>
/// Ecordia's platform team (system admins): prices, booking fee and time limits, discount codes, assessors (switch a
/// listing on for someone paying another way, suspend), problem reports, partners and API keys, and the registers.
/// Everything here is audited.
/// </summary>
public sealed class PlatformService(AssessDb db, IPayments payments, SettingsService settings, Notifier notify)
{
    // Prices: new purchases pay the new price; people already paying keep theirs (their Stripe price doesn't change).
    public async Task SetPriceAsync(string item, int? amountPence, string by, CancellationToken ct)
    {
        var p = await db.Prices.FirstOrDefaultAsync(x => x.Item == item, ct) ?? throw ApiProblem.NotFound("That price");
        if (amountPence is < 0 or > 100_000_00) throw ApiProblem.Invalid("Enter a price between £0 and £100,000.");
        if (p.AmountPence == amountPence) return;
        Audit.Add(db, "platform", by, "price.changed", "price", item, $"{Money.Format(p.AmountPence)} -> {Money.Format(amountPence)}");
        p.AmountPence = amountPence;
        p.UpdatedUtc = DateTime.UtcNow;
        p.UpdatedBy = by;
        await db.SaveChangesAsync(ct);
    }

    public async Task SetFeeAndTimesAsync(decimal percent, int minimumPence, int respondHours, int reviewDays, int fixDays, string by, CancellationToken ct)
    {
        if (percent is < 0 or > 50) throw ApiProblem.Invalid("The booking fee percentage must be between 0 and 50.");
        if (minimumPence is < 0 or > 100_00) throw ApiProblem.Invalid("The minimum fee must be between £0 and £100.");
        if (respondHours is < 1 or > 336) throw ApiProblem.Invalid("The time to respond must be between 1 hour and 2 weeks.");
        if (reviewDays is < 1 or > 30 || fixDays is < 1 or > 30) throw ApiProblem.Invalid("Working days must be between 1 and 30.");
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        await settings.SetAsync(SettingsService.FeePercent, percent.ToString(inv), by, ct);
        await settings.SetAsync(SettingsService.FeeMinimum, minimumPence.ToString(inv), by, ct);
        await settings.SetAsync(SettingsService.RespondHours, respondHours.ToString(inv), by, ct);
        await settings.SetAsync(SettingsService.ReviewDays, reviewDays.ToString(inv), by, ct);
        await settings.SetAsync(SettingsService.FixDays, fixDays.ToString(inv), by, ct);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Peer review: the IQA's fixed fee (before VAT) and the time limits.</summary>
    /// <summary>Messaging limits (section 11): each key with its allowed range, so a slip can't switch something off by accident.</summary>
    public static readonly (string Key, string Label, int Default, int Min, int Max)[] MessagingSettings =
    [
        (MessagingService.EnquiryMax, "Most assessors one enquiry can go to", 10, 1, 50),
        (MessagingService.AttachmentMb, "Largest file in a message (MB)", 10, 1, 25),
        (MessagingService.EditMinutes, "Minutes the sender has to edit a message", 5, 0, 60),
        (MessagingService.EmailAfterMinutes, "Minutes a message stays unread before the email alert", 5, 1, 240),
        (MessagingService.EmailGapMinutes, "Least minutes between email alerts for one conversation", 15, 1, 1440),
        (MessagingService.ReplyDays, "Days of replies the reply time is worked out from", 90, 7, 365),
        (MessagingService.ReplyMin, "Replies needed before the reply time shows", 5, 1, 50),
        (MessagingService.NonCircumventionMonths, "Months both sides book through the marketplace after first contact", 12, 0, 36),
        (MessagingService.RetentionYears, "Years messages are kept after the last booking between a pair", 6, 1, 15),
    ];

    public async Task SetMessagingSettingsAsync(IReadOnlyDictionary<string, int> values, string by, CancellationToken ct)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        foreach (var (key, label, _, min, max) in MessagingSettings)
        {
            if (!values.TryGetValue(key, out var v)) continue;
            if (v < min || v > max) throw ApiProblem.Invalid($"{label}: enter a number from {min} to {max}.");
            await settings.SetAsync(key, v.ToString(inv), by, ct);
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task SetDisputeSettingsAsync(int feePence, int windowDays, int acceptHours, int decideDays, string by, CancellationToken ct)
    {
        if (feePence is < 0 or > 1000_00) throw ApiProblem.Invalid("The review fee must be between £0 and £1,000.");
        if (windowDays is < 1 or > 30 || decideDays is < 1 or > 30) throw ApiProblem.Invalid("Working days must be between 1 and 30.");
        if (acceptHours is < 1 or > 336) throw ApiProblem.Invalid("The time to accept must be between 1 hour and 2 weeks.");
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        await settings.SetAsync(SettingsService.DisputeFee, feePence.ToString(inv), by, ct);
        await settings.SetAsync(SettingsService.DisputeWindowDays, windowDays.ToString(inv), by, ct);
        await settings.SetAsync(SettingsService.ReviewerAcceptHours, acceptHours.ToString(inv), by, ct);
        await settings.SetAsync(SettingsService.ReviewerDecideDays, decideDays.ToString(inv), by, ct);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// The launch incentives (spec 6). Each change is logged with who, when and the old and new values (SettingsService
    /// does that). New values apply to new sign-ups, referrals and centres from now; those who already qualified keep theirs.
    /// </summary>
    public async Task SetIncentivesAsync(int freeMonths, int reminderDays, int rewardMonthly, int rewardYearly, int cap, int freeBookings, int freeDays, string? launchDate, string by, CancellationToken ct)
    {
        if (freeMonths is < 0 or > 24) throw ApiProblem.Invalid("The free period must be 0 to 24 months (0 switches it off).");
        if (reminderDays is < 1 or > 60) throw ApiProblem.Invalid("The reminder must be 1 to 60 days before the free period ends.");
        if (rewardMonthly is < 0 or > 24 || rewardYearly is < 0 or > 24) throw ApiProblem.Invalid("Referral rewards must be 0 to 24 months.");
        if (cap is < 0 or > 100) throw ApiProblem.Invalid("The cap must be 0 to 100 referral rewards per term.");
        if (freeBookings is < 0 or > 100) throw ApiProblem.Invalid("Free bookings must be 0 to 100 (0 switches the offer off).");
        if (freeDays is < 1 or > 3650) throw ApiProblem.Invalid("The free bookings time limit must be 1 to 3,650 days.");
        if (!string.IsNullOrWhiteSpace(launchDate) && !DateOnly.TryParse(launchDate, System.Globalization.CultureInfo.InvariantCulture, out _)) throw ApiProblem.Invalid("Enter the launch date as a date.");
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        await settings.SetAsync(SettingsService.FreePeriodMonths, freeMonths.ToString(inv), by, ct);
        await settings.SetAsync(SettingsService.FreePeriodReminderDays, reminderDays.ToString(inv), by, ct);
        await settings.SetAsync(SettingsService.ReferralMonthsMonthly, rewardMonthly.ToString(inv), by, ct);
        await settings.SetAsync(SettingsService.ReferralMonthsYearly, rewardYearly.ToString(inv), by, ct);
        await settings.SetAsync(SettingsService.ReferralCap, cap.ToString(inv), by, ct);
        await settings.SetAsync(SettingsService.FreeBookings, freeBookings.ToString(inv), by, ct);
        await settings.SetAsync(SettingsService.FreeBookingsDays, freeDays.ToString(inv), by, ct);
        await settings.SetAsync(SettingsService.LaunchDate, launchDate?.Trim() ?? "", by, ct);
        await db.SaveChangesAsync(ct);
    }

    // Discount codes: never deleted, so who used each one is kept. Stopped and started again any time.
    public async Task<DiscountCode> CreateDiscountAsync(DiscountInput i, string by, CancellationToken ct)
    {
        var code = string.IsNullOrWhiteSpace(i.Code) ? GenerateCode() : i.Code.Trim().ToUpperInvariant();
        if (!System.Text.RegularExpressions.Regex.IsMatch(code, "^[A-Z0-9-]{4,30}$")) throw ApiProblem.Invalid("Codes are 4 to 30 letters, numbers or dashes.");
        if (await db.DiscountCodes.AnyAsync(d => d.Code == code, ct)) throw ApiProblem.Conflict("That code already exists.");
        if ((i.PercentOff is null) == (i.AmountOffPence is null)) throw ApiProblem.Invalid("Enter either a percentage off or an amount off.");
        if (i.PercentOff is { } p && (p <= 0 || p > 100)) throw ApiProblem.Invalid("A percentage off must be more than 0 and up to 100.");
        if (i.AmountOffPence is { } amt && amt <= 0) throw ApiProblem.Invalid("Enter an amount off more than £0.");
        if (i.Duration is not ("once" or "forever" or "repeating")) throw ApiProblem.Invalid("Choose how long the discount lasts.");
        if (i.Duration == "repeating" && i.Years is not (>= 1 and <= 5)) throw ApiProblem.Invalid("Enter how many years the discount lasts (1 to 5).");
        var prices = await db.Prices.ToListAsync(ct);
        var items = i.AppliesTo.Where(x => prices.Any(p => p.Item == x)).ToList();
        var d = new DiscountCode
        {
            Id = Guid.CreateVersion7(), Code = code, Description = i.Description?.Trim(), PercentOff = i.PercentOff, AmountOffPence = i.AmountOffPence,
            AppliesTo = string.Join(',', items), Duration = i.Duration, Years = i.Duration == "repeating" ? i.Years : null, EndsOn = i.EndsOn, MaxUses = i.MaxUses,
            Active = true, CreatedUtc = DateTime.UtcNow, CreatedBy = by,
        };
        // Stripe needs the products to exist so the coupon names only this product's own products.
        foreach (var price in prices.Where(p => p.StripeProductId is null && p.AmountPence is not null))
        {
            var (productId, priceId) = await payments.EnsurePriceAsync(price.Item, price.Name, price.Interval, price.AmountPence!.Value, null, ct);
            price.StripeProductId = productId;
            price.StripePriceId = priceId;
            price.StripePriceAmount = price.AmountPence;
        }
        var productIds = prices.Where(p => p.StripeProductId is not null && (items.Count == 0 || items.Contains(p.Item))).Select(p => p.StripeProductId!).ToList();
        if (productIds.Count == 0) throw ApiProblem.Conflict("Set the prices first: a code needs something to apply to.");
        (d.StripeCouponId, d.StripePromotionCodeId) = await payments.CreateDiscountAsync(d, productIds, ct);
        db.DiscountCodes.Add(d);
        Audit.Add(db, "platform", by, "discount.created", "discount", d.Id.ToString(), $"{code}: {d.Terms.Describe()}");
        await db.SaveChangesAsync(ct);
        return d;
    }

    public async Task SetDiscountActiveAsync(Guid id, bool active, string by, CancellationToken ct)
    {
        var d = await db.DiscountCodes.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw ApiProblem.NotFound("That code");
        if (d.StripePromotionCodeId is not null) await payments.SetPromotionActiveAsync(d.StripePromotionCodeId, active, ct);
        d.Active = active;
        Audit.Add(db, "platform", by, active ? "discount.started" : "discount.stopped", "discount", d.Id.ToString(), d.Code);
        await db.SaveChangesAsync(ct);
    }

    public static string GenerateCode()
    {
        const string chars = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
        return "ASSESS-" + new string(Enumerable.Range(0, 6).Select(_ => chars[System.Security.Cryptography.RandomNumberGenerator.GetInt32(chars.Length)]).ToArray());
    }

    // Assessors
    public async Task ArrangeAsync(Guid assessorId, DateOnly? until, string? note, string by, CancellationToken ct)
    {
        var a = await db.Assessors.FirstOrDefaultAsync(x => x.Id == assessorId, ct) ?? throw ApiProblem.NotFound("That assessor");
        a.ArrangedUntil = until;
        a.ArrangedNote = note?.Trim();
        if (until is not null && a.Status is AssessorStatus.Unpaid or AssessorStatus.Ended) a.Status = AssessorStatus.Listed;
        if (until is null && a.SubscriptionId is null && a.Status == AssessorStatus.Listed) a.Status = AssessorStatus.Ended;
        Audit.Add(db, "platform", by, until is null ? "listing.arranged_off" : "listing.arranged_on", "assessor", a.Id.ToString(), until is null ? null : $"until {until:yyyy-MM-dd}: {note}");
        await db.SaveChangesAsync(ct);
    }

    public async Task SuspendAsync(Guid assessorId, string what, bool on, string? reason, string by, CancellationToken ct)
    {
        var a = await db.Assessors.FirstOrDefaultAsync(x => x.Id == assessorId, ct) ?? throw ApiProblem.NotFound("That assessor");
        if (on && string.IsNullOrWhiteSpace(reason)) throw ApiProblem.Invalid("Say why, for the audit trail.");
        if (what == "badge") a.BadgeSuspendedUtc = on ? DateTime.UtcNow : null;
        else if (what == "profile")
        {
            if (on) { a.Status = AssessorStatus.Suspended; a.SuspendedReason = reason!.Trim(); }
            else { a.Status = a.InSearch(DateTime.UtcNow) || a.PaidUntilUtc > DateTime.UtcNow || a.ArrangedUntil >= DateOnly.FromDateTime(DateTime.UtcNow) ? AssessorStatus.Listed : AssessorStatus.Ended; a.SuspendedReason = null; }
        }
        else throw ApiProblem.Invalid("Choose the badge or the profile.");
        Audit.Add(db, "platform", by, $"assessor.{what}_{(on ? "suspended" : "restored")}", "assessor", a.Id.ToString(), reason);
        await db.SaveChangesAsync(ct);
        if (on)
            await notify.ToAssessorAccountAsync(a.Id, what == "badge" ? "Your Verified badge is suspended" : "Your profile is suspended",
                $"<p>Ecordia has suspended your {(what == "badge" ? "Verified badge" : "profile")} while a reported problem is looked at. Bookings you already have carry on.</p><p>Please reply to support@ecordia.co.uk if you have questions.</p>", "/Assessor", "Your profile", ct);
    }

    public async Task CloseProblemAsync(Guid reportId, string status, string? outcome, string by, CancellationToken ct)
    {
        var r = await db.ProblemReports.FirstOrDefaultAsync(x => x.Id == reportId, ct) ?? throw ApiProblem.NotFound("That report");
        if (status is not ("actioned" or "closed" or "open")) throw ApiProblem.Invalid("Choose what happened.");
        r.Status = status;
        r.Outcome = outcome?.Trim();
        r.ClosedUtc = status == "open" ? null : DateTime.UtcNow;
        Audit.Add(db, "platform", by, "problem." + status, "problem", r.Id.ToString(), outcome);
        await db.SaveChangesAsync(ct);
    }

    // Partners and API keys
    public async Task<Partner> AddPartnerAsync(string name, string? webhookUrl, string? launchUrl, string by, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name)) throw ApiProblem.Invalid("Enter the partner's name.");
        var p = new Partner { Id = Guid.CreateVersion7(), Name = name.Trim(), WebhookUrl = webhookUrl?.Trim(), LaunchUrl = launchUrl?.Trim(), WebhookSecret = "whsec_" + Secrets.NewToken(24), CreatedUtc = DateTime.UtcNow };
        db.Partners.Add(p);
        Audit.Add(db, "platform", by, "partner.added", "partner", p.Id.ToString(), p.Name);
        await db.SaveChangesAsync(ct);
        return p;
    }

    public async Task UpdatePartnerAsync(Guid id, string? webhookUrl, string? launchUrl, bool dpaSigned, string by, CancellationToken ct)
    {
        var p = await db.Partners.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw ApiProblem.NotFound("That partner");
        p.WebhookUrl = string.IsNullOrWhiteSpace(webhookUrl) ? null : webhookUrl.Trim();
        p.LaunchUrl = string.IsNullOrWhiteSpace(launchUrl) ? null : launchUrl.Trim();
        p.DpaAcceptedUtc = dpaSigned ? p.DpaAcceptedUtc ?? DateTime.UtcNow : null;
        Audit.Add(db, "platform", by, "partner.updated", "partner", p.Id.ToString());
        await db.SaveChangesAsync(ct);
    }

    /// <summary>A new API key: shown once, stored only as a hash.</summary>
    public async Task<string> NewApiKeyAsync(Guid partnerId, string name, string by, CancellationToken ct)
    {
        var p = await db.Partners.FirstOrDefaultAsync(x => x.Id == partnerId, ct) ?? throw ApiProblem.NotFound("That partner");
        if (p.DpaAcceptedUtc is null) throw ApiProblem.Conflict("Record the partner's signed data processing agreement first.");
        var key = "ea_" + Secrets.NewToken(32);
        db.ApiKeys.Add(new ApiKey { Id = Guid.CreateVersion7(), PartnerId = p.Id, Name = string.IsNullOrWhiteSpace(name) ? "API key" : name.Trim(), Prefix = key[..10], KeyHash = Secrets.Hash(key), CreatedUtc = DateTime.UtcNow });
        Audit.Add(db, "platform", by, "api_key.created", "partner", p.Id.ToString(), name);
        await db.SaveChangesAsync(ct);
        return key;
    }

    public async Task RevokeApiKeyAsync(Guid keyId, string by, CancellationToken ct)
    {
        var k = await db.ApiKeys.FirstOrDefaultAsync(x => x.Id == keyId, ct) ?? throw ApiProblem.NotFound("That key");
        k.RevokedUtc ??= DateTime.UtcNow;
        Audit.Add(db, "platform", by, "api_key.revoked", "partner", k.PartnerId.ToString(), k.Prefix);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Imports register rows by hand as CSV lines "code,title,level": adds new rows and updates titles. A by-hand import
    /// is a top-up, not the whole register, so it never withdraws anything: only the nightly routines, which read the
    /// whole national feeds, count missing entries as withdrawn (pasting 5 rows once marked all 146,000 live aims).
    /// </summary>
    public async Task<(int Added, int Updated)> ImportRegisterAsync(string kind, string csv, string by, CancellationToken ct)
    {
        if (kind is not ("aim" or "standard")) throw ApiProblem.Invalid("Choose learning aims or standards.");
        var rows = new Dictionary<string, (string Title, string? Level)>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in csv.Split('\n'))
        {
            var cells = Csv.SplitLine(raw.TrimEnd('\r'));
            if (cells.Count < 2 || string.IsNullOrWhiteSpace(cells[0]) || cells[0].Equals("code", StringComparison.OrdinalIgnoreCase)) continue;
            var code = cells[0].Trim().ToUpperInvariant();
            if (code.Length > 20) continue;
            rows[code] = (cells[1].Trim(), cells.Count > 2 ? cells[2].Trim() : null);
        }
        if (rows.Count == 0) throw ApiProblem.Invalid("No rows found. Each line should be: code, title, level.");
        var codes = rows.Keys.ToList();
        var existing = await db.Register.Where(r => r.Kind == kind && codes.Contains(r.Code)).ToDictionaryAsync(r => r.Code, StringComparer.OrdinalIgnoreCase, ct);
        int added = 0, updated = 0;
        foreach (var (code, (title, level)) in rows)
        {
            if (existing.TryGetValue(code, out var e))
            {
                if (e.Title != title || e.Level != level || e.Retired) { e.Title = title; e.Level = level; e.Retired = false; updated++; }
            }
            else
            {
                // A by-hand import has no dates: an aim is treated as operating from today, so it can be chosen.
                db.Register.Add(new RegisterEntry { Kind = kind, Code = code, Title = title.Length > 300 ? title[..300] : title, Level = level,
                    OperationalStartDate = kind == "aim" ? DateOnly.FromDateTime(DateTime.UtcNow) : null, UpdatedUtc = DateTime.UtcNow });
                added++;
            }
        }
        Audit.Add(db, "platform", by, "register.imported", "register", kind, $"{added} added, {updated} updated");
        await db.SaveChangesAsync(ct);
        return (added, updated);
    }
}

public static class Csv
{
    public static List<string> SplitLine(string line)
    {
        var cells = new List<string>();
        var sb = new System.Text.StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else sb.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { cells.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        cells.Add(sb.ToString());
        return cells;
    }

    /// <summary>A cell safe to open in Excel (no formula injection).</summary>
    public static string Cell(object? v)
    {
        var s = v?.ToString() ?? "";
        if (s.Length > 0 && "=+-@\t\r".Contains(s[0])) s = "'" + s;
        return s.Contains(',') || s.Contains('"') || s.Contains('\n') ? $"\"{s.Replace("\"", "\"\"")}\"" : s;
    }
}
