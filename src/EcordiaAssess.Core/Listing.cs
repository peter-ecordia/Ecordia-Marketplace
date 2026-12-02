namespace EcordiaAssess.Core;

public static class AssessorStatus
{
    public const string Unpaid = "unpaid";
    public const string Listed = "listed";
    public const string Paused = "paused";
    public const string Ended = "ended";
    public const string Suspended = "suspended";

    public static string Label(string s) => s switch
    {
        Unpaid => "Not paid yet",
        Listed => "Listed",
        Paused => "Hidden by you",
        Ended => "Subscription ended",
        Suspended => "Suspended by Ecordia",
        _ => s,
    };
}

/// <summary>What a centre sees about an assessor's verification (spec 4). The badge is only a guide.</summary>
public sealed record VerificationView(bool Verified, string? ByKind, DateTime? WhenUtc, int Count, bool BadgeSuspended)
{
    public string Badge => BadgeSuspended ? "Badge suspended" : Verified ? "Verified" : "Unverified";

    public string Describe() => BadgeSuspended
        ? "Ecordia has suspended this badge while a reported problem is looked at."
        : !Verified ? "No centre has checked this assessor's credentials yet."
        : $"First verified by {WithArticle(CentreKinds.Label(ByKind).ToLowerInvariant())} on {WhenUtc:d MMMM yyyy}"
          + (Count > 1 ? $", and confirmed by {Count - 1} more centre{(Count - 1 == 1 ? "" : "s")} since." : ".");

    private static string WithArticle(string noun) =>
        (noun.Length > 0 && "aeio".Contains(noun[0]) ? "an " : "a ") + noun;
}

public static class Compliance
{
    public enum State { Missing, Current, ExpiringSoon, Expired }

    public static State StateOf(DateOnly? expiresOn, DateOnly today, int soonDays = 30) =>
        expiresOn is not { } e ? State.Current
        : e < today ? State.Expired
        : e <= today.AddDays(soonDays) ? State.ExpiringSoon
        : State.Current;

    public static string Label(State s) => s switch
    {
        State.Missing => "Not uploaded",
        State.Current => "Current",
        State.ExpiringSoon => "Expires soon",
        State.Expired => "Expired",
        _ => "",
    };
}

/// <summary>Whether an assessor shows in search: listed, paid (or arranged by Ecordia) and not suspended.</summary>
public static class Searchable
{
    public static bool Is(string status, DateTime? paidUntilUtc, DateOnly? arrangedUntil, DateTime nowUtc) =>
        status == AssessorStatus.Listed
        && ((paidUntilUtc is { } p && p > nowUtc) || (arrangedUntil is { } a && a >= DateOnly.FromDateTime(nowUtc)));
}

/// <summary>A discount code on an assessor's subscription (spec: Peter's paid-features rule).</summary>
public sealed record DiscountTerms(decimal? PercentOff, int? AmountOffPence, string Duration, int? Years)
{
    /// <summary>What comes off one payment of <paramref name="beforeVatPence"/>, before VAT.</summary>
    public int OffPence(int beforeVatPence) =>
        Math.Min(beforeVatPence, PercentOff is { } pc ? Money.Round(beforeVatPence * pc / 100m) : AmountOffPence ?? 0);

    public string Describe() =>
        (PercentOff is { } p ? $"{p:0.##}% off" : $"{Money.Format(AmountOffPence ?? 0)} off")
        + Duration switch
        {
            "once" => " the first payment",
            "forever" => " every payment",
            _ => $" for the first {Years} year{(Years == 1 ? "" : "s")}",
        };
}

/// <summary>What the assessor pays today for a listing: before VAT, the code, VAT at 20%, and the total.</summary>
public sealed record ListingCharge(int PricePence, int OffPence, int BeforeVatPence, int VatPence, int TotalPence)
{
    public static ListingCharge For(int pricePence, DiscountTerms? discount)
    {
        var off = discount?.OffPence(pricePence) ?? 0;
        var before = pricePence - off;
        var vat = Money.VatOn(before, Money.VatRate);
        return new(pricePence, off, before, vat, before + vat);
    }
}
