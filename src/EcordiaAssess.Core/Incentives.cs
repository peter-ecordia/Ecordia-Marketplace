namespace EcordiaAssess.Core;

/// <summary>Launch incentives (Peter's "Assessor Marketplace – Launch Incentives", v1, 2 Dec 2026).</summary>
public static class Incentives
{
    /// <summary>
    /// When the referrer's current subscription term began, for the cap on rewards (spec 3.2). Yearly: the last
    /// renewal (so free months push the next reset back with the renewal). Monthly: every 12 months from the first
    /// payment. Not paid yet: the start of their subscription.
    /// </summary>
    public static DateTime TermStart(string? interval, DateTime? lastRenewalUtc, DateTime? firstPaidUtc, DateTime subscribedUtc, DateTime nowUtc)
    {
        if (interval == "month")
        {
            var start = firstPaidUtc ?? subscribedUtc;
            while (start.AddMonths(12) <= nowUtc) start = start.AddMonths(12);
            return start;
        }
        return lastRenewalUtc ?? firstPaidUtc ?? subscribedUtc;
    }

    /// <summary>A reward earned now counts unless the cap for this term is already reached (further referrals are still tracked).</summary>
    public static bool WithinCap(int rewardsThisTerm, int cap) => cap > 0 && rewardsThisTerm < cap;

    /// <summary>Free months move the next payment back: the new date the subscription is paid up to.</summary>
    public static DateTime Extend(DateTime paidUntilUtc, int months) => paidUntilUtc.AddMonths(months);

    /// <summary>Free bookings a centre has left (spec 4): its offer, less those used, while the offer lasts.</summary>
    public static int FreeBookingsLeft(int? offered, DateTime? untilUtc, int used, DateTime nowUtc) =>
        offered is not { } n || untilUtc is not { } until || until < nowUtc ? 0 : Math.Max(0, n - used);

    /// <summary>
    /// When a centre's free-bookings offer ends: the given number of days from the later of the marketplace launch
    /// and the day the centre joined (centres joining later from other e-portfolios get it from the day they connect).
    /// </summary>
    public static DateTime FreeBookingsUntil(DateOnly? launch, DateTime joinedUtc, int days)
    {
        var from = launch is { } l && l.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc) > joinedUtc ? l.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc) : joinedUtc;
        return from.AddDays(days);
    }

    /// <summary>A UK mobile in one form (07…), for matching repeat sign-ups and self-referrals. Null if it isn't one.</summary>
    public static string? NormaliseMobile(string? mobile)
    {
        if (string.IsNullOrWhiteSpace(mobile)) return null;
        var digits = new string(mobile.Where(char.IsDigit).ToArray());
        if (digits.StartsWith("44")) digits = "0" + digits[2..];
        return digits.Length == 11 && digits.StartsWith("07") ? digits : null;
    }

    public static string NewReferralCode()
    {
        const string chars = "23456789ABCDEFGHJKMNPQRSTUVWXYZ";
        return new string(Enumerable.Range(0, 8).Select(_ => chars[System.Security.Cryptography.RandomNumberGenerator.GetInt32(chars.Length)]).ToArray());
    }
}

public static class ReferralStatus
{
    public const string SignedUp = "signed_up";
    public const string InFreePeriod = "in_free_period";
    public const string Rewarded = "rewarded";
    public const string Capped = "capped";
    public const string Held = "held";
    public const string Withdrawn = "withdrawn";
    public const string SelfReferral = "self_referral";

    public static string Label(string s) => s switch
    {
        SignedUp => "Signed up, not paid yet",
        InFreePeriod => "In their free period",
        Rewarded => "Paid: you earned free months",
        Capped => "Paid: over this term's limit, so no reward",
        Held => "Paid: reward held until you resubscribe",
        Withdrawn => "Reward withdrawn (payment refunded)",
        SelfReferral => "Not counted (your own account)",
        _ => s,
    };
}

/// <summary>Which entries on the national registers assessors can choose (spec 5).</summary>
public static class RegisterRules
{
    /// <summary>
    /// Every published standard can be chosen, including ones closed to new starts. A regulated qualification can be
    /// chosen once its Ofqual regulation start date has passed (even if it starts operating later); one with no
    /// regulation start date once its LARS operational start date has. End dates make no difference.
    /// </summary>
    public static bool Selectable(string kind, DateOnly? regulationStart, DateOnly? operationalStart, DateOnly today) =>
        kind == "standard" || (regulationStart is { } r ? r <= today : operationalStart is { } o && o <= today);
}
