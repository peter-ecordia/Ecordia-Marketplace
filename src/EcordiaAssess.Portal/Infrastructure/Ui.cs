using EcordiaAssess.Core;

namespace EcordiaAssess.Portal.Infrastructure;

/// <summary>Small helpers for the look: initials avatars, a steady colour per name, day dividers and greetings.</summary>
public static class Ui
{
    /// <summary>Up to two initials from a person's or centre's name ("Alex Rivers" → "AR").</summary>
    public static string Initials(string? name)
    {
        var parts = (name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(p => char.IsLetter(p[0])).ToArray();
        if (parts.Length == 0) return "?";
        var first = char.ToUpperInvariant(parts[0][0]);
        return parts.Length == 1 ? first.ToString() : $"{first}{char.ToUpperInvariant(parts[^1][0])}";
    }

    /// <summary>One of six avatar colours (tone-0 … tone-5), always the same for the same name. Each pair meets 4.5:1 in light and dark.</summary>
    public static string Tone(string? name)
    {
        var h = 0;
        foreach (var c in name ?? "") h = unchecked(h * 31 + c);
        return $"tone-{(h & 0x7fffffff) % 6}";
    }

    /// <summary>"Today", "Yesterday", a weekday within the last week, else "3 December 2026" (UK time).</summary>
    public static string Day(DateTime utc, DateTime nowUtc)
    {
        var d = DateOnly.FromDateTime(Uk.Local(utc));
        var today = DateOnly.FromDateTime(Uk.Local(nowUtc));
        var ago = today.DayNumber - d.DayNumber;
        return ago switch
        {
            0 => "Today",
            1 => "Yesterday",
            > 1 and < 7 => d.ToString("dddd"),
            _ => d.ToString(d.Year == today.Year ? "d MMMM" : "d MMMM yyyy"),
        };
    }

    public static string Greeting(DateTime nowUtc) => Uk.Local(nowUtc).Hour switch
    {
        < 12 => "Good morning",
        < 18 => "Good afternoon",
        _ => "Good evening",
    };

    /// <summary>The first word of a name, or nothing when the "name" is an email address.</summary>
    public static string FirstName(string? name) => (name ?? "").Contains('@') ? "" : (name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
}

/// <summary>A 12-month bar chart on a dashboard (Shared/_MonthChart): money per month, oldest first.</summary>
public sealed record MonthChartView(string Title, string Describe, IReadOnlyList<(DateOnly Month, int Pence)> Months, string Link, string LinkText, string Footnote)
{
    /// <summary>The last 12 months (this one included), each with the pence of the items closed in it (UK time).</summary>
    public static List<(DateOnly Month, int Pence)> Group(IEnumerable<(DateTime? Utc, int Pence)> items, DateTime nowUtc)
    {
        var today = DateOnly.FromDateTime(Uk.Local(nowUtc));
        var thisMonth = new DateOnly(today.Year, today.Month, 1);
        var list = items.Where(i => i.Utc is not null).Select(i => (Local: Uk.Local(i.Utc!.Value), i.Pence)).ToList();
        return Enumerable.Range(0, 12).Select(n => thisMonth.AddMonths(n - 11))
            .Select(m => (m, list.Where(i => i.Local.Year == m.Year && i.Local.Month == m.Month).Sum(i => i.Pence))).ToList();
    }
}
