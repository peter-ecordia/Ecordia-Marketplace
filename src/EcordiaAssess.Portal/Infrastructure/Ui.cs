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

    public static string FirstName(string? name) => (name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
}
