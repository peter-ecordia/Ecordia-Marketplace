using System.Globalization;

namespace EcordiaAssess.Core;

/// <summary>Money is kept in whole pence. VAT is a fixed 20% (Peter's standing rule for anything paid online).</summary>
public static class Money
{
    public const decimal VatRate = 0.20m;

    private static readonly CultureInfo Uk = CultureInfo.GetCultureInfo("en-GB");

    public static int Round(decimal pence) => (int)Math.Round(pence, MidpointRounding.AwayFromZero);

    public static int VatOn(int pence, decimal rate) => Round(pence * rate);

    /// <summary>"£1,234.50", or "£12" for whole pounds.</summary>
    public static string Format(int pence) =>
        pence % 100 == 0 ? (pence / 100m).ToString("£#,##0", Uk) : (pence / 100m).ToString("£#,##0.00", Uk);

    public static string Format(int? pence) => pence is { } p ? Format(p) : "–";

    /// <summary>Reads "12", "12.5", "£1,200.00" as pence. Null when it isn't a sensible amount.</summary>
    public static int? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim().Replace("£", "").Replace(",", "");
        if (!decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out var pounds) || pounds < 0 || pounds > 1_000_000) return null;
        return Round(pounds * 100);
    }
}

/// <summary>
/// The booking fee Ecordia adds on top of the assessor's quote: a percentage of the work before VAT, or a minimum,
/// whichever is higher (spec 7). The assessor receives their full quote. VAT is added to the fee.
/// </summary>
public sealed record FeeSettings(decimal Percent, int MinimumPence)
{
    public static readonly FeeSettings Default = new(10m, 500);

    public int FeeFor(int workBeforeVatPence) =>
        workBeforeVatPence <= 0 ? 0 : Math.Max(Money.Round(workBeforeVatPence * Percent / 100m), MinimumPence);
}

/// <summary>The time limits (system admins change them on Platform › Prices and fees).</summary>
public sealed record TimeLimits(int RespondHours, int ReviewWorkingDays, int FixWorkingDays)
{
    public static readonly TimeLimits Default = new(48, 3, 5);
}

/// <summary>Working days: Monday to Friday, UK time. Bank holidays are not skipped yet.</summary>
public static class WorkingDays
{
    private static readonly TimeZoneInfo London = TimeZoneInfo.FindSystemTimeZoneById("Europe/London");

    /// <summary>The same UK time of day, <paramref name="days"/> working days after <paramref name="utc"/>. From a weekend, counting starts on Monday.</summary>
    public static DateTime AddUtc(DateTime utc, int days)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), London);
        while (local.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            local = local.Date.AddDays(1).AddHours(9);
        var added = 0;
        while (added < days)
        {
            local = local.AddDays(1);
            if (local.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)) added++;
        }
        return TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), London);
    }
}
