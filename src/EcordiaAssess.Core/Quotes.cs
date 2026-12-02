namespace EcordiaAssess.Core;

/// <summary>The kinds of line on a quote (spec 3 and 5): the fee, then each expense on its own line.</summary>
public static class LineKinds
{
    public const string Hourly = "hourly";
    public const string PerAssessment = "per_assessment";
    public const string Mileage = "mileage";
    public const string TravelTime = "travel_time";
    public const string Day = "day";
    public const string HalfDay = "half_day";
    /// <summary>Anything not covered by a fixed rate (train fares, parking…): paid only with a receipt.</summary>
    public const string Expense = "expense";

    public static readonly string[] All = [Hourly, PerAssessment, Mileage, TravelTime, Day, HalfDay, Expense];

    public static bool IsValid(string kind) => All.Contains(kind);

    /// <summary>Not covered by a fixed rate, so a receipt is needed (spec 6: "Expenses without a receipt are not paid").</summary>
    public static bool NeedsReceipt(string kind) => kind == Expense;

    public static string Label(string kind) => kind switch
    {
        Hourly => "Assessment time (hours, capped)",
        PerAssessment => "Assessments",
        Mileage => "Mileage (miles)",
        TravelTime => "Travel time (hours)",
        Day => "Observation days",
        HalfDay => "Observation half-days",
        Expense => "Other expense (receipt needed)",
        _ => kind,
    };

    public static string Unit(string kind) => kind switch
    {
        Hourly or TravelTime => "hour",
        PerAssessment => "assessment",
        Mileage => "mile",
        Day => "day",
        HalfDay => "half-day",
        _ => "item",
    };
}

public sealed record QuoteLineInput(string Kind, string Label, decimal Quantity, int UnitPence)
{
    public int AmountPence => Money.Round(Quantity * UnitPence);
}

/// <param name="SubtotalPence">The assessor's work and expenses before VAT.</param>
/// <param name="VatPence">VAT on the work (0 when the assessor isn't VAT-registered).</param>
/// <param name="TotalPence">What the assessor receives.</param>
/// <param name="FeePence">Ecordia's booking fee before VAT.</param>
/// <param name="FeeVatPence">VAT on the booking fee.</param>
/// <param name="HoldPence">What's held on the centre's card: the quoted total plus Ecordia's fee and its VAT.</param>
public sealed record QuoteTotals(int SubtotalPence, int VatPence, int TotalPence, int FeePence, int FeeVatPence, int HoldPence);

public static class QuoteMaths
{
    public const int MaxLines = 20;

    /// <summary>What's wrong with a quote, or null. Hourly work must be quoted as a capped number of hours.</summary>
    public static string? Problem(IReadOnlyList<QuoteLineInput> lines)
    {
        if (lines.Count == 0) return "Add at least one line to the quote.";
        if (lines.Count > MaxLines) return $"A quote can have up to {MaxLines} lines.";
        foreach (var l in lines)
        {
            if (!LineKinds.IsValid(l.Kind)) return "One of the lines isn't a kind of fee or expense we know.";
            if (string.IsNullOrWhiteSpace(l.Label)) return "Give every line a description.";
            if (l.Quantity <= 0 || l.Quantity > 10_000) return $"\"{l.Label}\": enter a quantity more than 0.";
            if (l.UnitPence < 0 || l.UnitPence > 10_000_00) return $"\"{l.Label}\": enter a rate between £0 and £10,000.";
        }
        if (!lines.Any(l => l.Kind is LineKinds.Hourly or LineKinds.PerAssessment or LineKinds.Day or LineKinds.HalfDay))
            return "Include the assessment fee: hours, assessments, or observation days.";
        if (lines.Sum(l => (long)l.AmountPence) <= 0) return "The quote comes to £0.";
        return null;
    }

    public static QuoteTotals Totals(IEnumerable<int> lineAmounts, decimal vatRate, FeeSettings fee)
    {
        var subtotal = lineAmounts.Sum();
        var vat = Money.VatOn(subtotal, vatRate);
        var feePence = fee.FeeFor(subtotal);
        var feeVat = Money.VatOn(feePence, Money.VatRate);
        return new QuoteTotals(subtotal, vat, subtotal + vat, feePence, feeVat, subtotal + vat + feePence + feeVat);
    }

    public static QuoteTotals Totals(IReadOnlyList<QuoteLineInput> lines, decimal vatRate, FeeSettings fee) =>
        Totals(lines.Select(l => l.AmountPence), vatRate, fee);
}

/// <summary>A quoted line and what the assessor claims against it on submission.</summary>
public sealed record ClaimLine(Guid LineId, string Kind, decimal QuotedQuantity, int UnitPence, decimal ClaimedQuantity, bool HasReceipt);

/// <param name="WorkPence">What the assessor is paid (including their VAT).</param>
/// <param name="FeePence">Ecordia's fee including its VAT.</param>
/// <param name="CapturePence">What's taken from the card: never more than the hold.</param>
public sealed record Settlement(IReadOnlyDictionary<Guid, (decimal Quantity, int Pence)> Lines, QuoteTotals Totals, int WorkPence, int FeePence, int CapturePence);

public static class Settle
{
    /// <summary>
    /// What the card is finally charged (spec 6): the actual amount, never more than the approved hold. Each line is
    /// paid for what was claimed, up to what was quoted (anything more needs an approved quote change first). Expenses
    /// not covered by a fixed rate are paid only with a receipt. The fee is worked out again on the actual work.
    /// </summary>
    public static Settlement Work(IReadOnlyList<ClaimLine> lines, decimal vatRate, FeeSettings fee, int holdPence)
    {
        var paid = new Dictionary<Guid, (decimal, int)>();
        foreach (var l in lines)
        {
            var qty = Math.Clamp(l.ClaimedQuantity, 0, l.QuotedQuantity);
            if (LineKinds.NeedsReceipt(l.Kind) && !l.HasReceipt) qty = 0;
            paid[l.LineId] = (qty, Money.Round(qty * l.UnitPence));
        }
        var totals = QuoteMaths.Totals(paid.Values.Select(v => v.Item2), vatRate, fee);
        var work = totals.TotalPence;
        var feeAll = totals.FeePence + totals.FeeVatPence;
        if (work + feeAll > holdPence)
        {
            // Can only happen through a minimum fee on a smaller job: the assessor still gets their work, the fee gives way.
            feeAll = Math.Max(0, holdPence - work);
            work = Math.Min(work, holdPence);
        }
        return new Settlement(paid, totals, work, feeAll, work + feeAll);
    }
}
