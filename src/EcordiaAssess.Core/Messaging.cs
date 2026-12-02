using System.Text;
using System.Text.RegularExpressions;

namespace EcordiaAssess.Core;

/// <summary>
/// The rules for messaging (build plan v3 section 11): what the send box checks a message for, editing, quiet hours,
/// when alerts are due, stripping a reply by email back to what was typed, and average reply time in working hours.
/// </summary>
public static partial class MessageRules
{
    public const int MaxBodyLength = 8000;

    /// <summary>The sender can edit for a few minutes after sending (11.4).</summary>
    public static bool CanEdit(DateTime createdUtc, DateTime nowUtc, int minutes) => nowUtc - createdUtc <= TimeSpan.FromMinutes(minutes);

    // ULNs are 10 digits and never start with 0 (UK phone numbers do).
    [GeneratedRegex(@"(?<![\d+])[1-9]\d{9}(?!\d)")]
    private static partial Regex UlnPattern();

    // "learner Jane Smith", "my apprentice Tom", "candidate: Priya Shah".
    [GeneratedRegex(@"\b(?i:learner|learners|apprentice|apprentices|candidate|candidates|student|students|trainee)'?s?:?\s+(?:called\s+|named\s+)?[A-Z][a-z'\-]+(\s+[A-Z][a-z'\-]+)?")]
    private static partial Regex LearnerNamePattern();

    /// <summary>
    /// Whether the text looks like it names a learner or gives a ULN (11.4). Known learner references from the pair's
    /// bookings are matched too. The message still sends: this only decides whether the reminder shows.
    /// </summary>
    public static bool LooksLikeLearnerData(string? text, IEnumerable<string>? knownLearnerRefs = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (UlnPattern().IsMatch(text) || LearnerNamePattern().IsMatch(text)) return true;
        return knownLearnerRefs?.Any(r => r.Trim().Length >= 4 && text.Contains(r.Trim(), StringComparison.OrdinalIgnoreCase)) == true;
    }

    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}")]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"(?<![\w.])(\+44\s?\(?0?\)?|0)\s?\d(?:[\s\-]?\d){8,10}(?!\d)")]
    private static partial Regex PhonePattern();

    [GeneratedRegex(@"\b(https?://|www\.)\S+|\b[a-z0-9\-]+\.(co\.uk|com|org\.uk|org|net|uk|io|me)\b", RegexOptions.IgnoreCase)]
    private static partial Regex LinkPattern();

    /// <summary>A phone number, email address or web link: before a pair's first booking the sender is reminded (11.8).</summary>
    public static bool LooksOffPlatform(string? text) =>
        !string.IsNullOrWhiteSpace(text) && (EmailPattern().IsMatch(text) || PhonePattern().IsMatch(text) || LinkPattern().IsMatch(text));

    /// <summary>The line every alert email carries; a reply by email is cut at it.</summary>
    public const string ReplyAboveLine = "Reply above this line to answer in Ecordia Assess";

    [GeneratedRegex(@"^\s*On\s.{3,200}wrote:\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex OnWrotePattern();

    [GeneratedRegex(@"^\s*(From|Sent|To|Subject|Date):\s", RegexOptions.IgnoreCase)]
    private static partial Regex HeaderPattern();

    /// <summary>
    /// What someone typed in a reply by email (11.5): quoted text (lines starting "&gt;", "On … wrote:", Outlook's
    /// "From:" block, our "reply above this line" marker) and signatures ("-- ", "Sent from my …", "Get Outlook") are
    /// cut off.
    /// </summary>
    public static string StripEmailReply(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var kept = new List<string>();
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            if (line.Contains(ReplyAboveLine, StringComparison.OrdinalIgnoreCase)) break;
            if (line.StartsWith('>')) break;
            if (OnWrotePattern().IsMatch(line)) break;
            if (line.Trim().StartsWith("-----Original Message", StringComparison.OrdinalIgnoreCase) || line.Trim().StartsWith("________________")) break;
            if (line == "--" || line == "-- ") break;
            if (line.StartsWith("Sent from my ", StringComparison.OrdinalIgnoreCase) || line.StartsWith("Get Outlook for", StringComparison.OrdinalIgnoreCase)) break;
            if (HeaderPattern().IsMatch(line) && kept.Count > 0 && string.IsNullOrWhiteSpace(kept[^1])) break;
            kept.Add(line);
        }
        return string.Join('\n', kept).Trim();
    }

    /// <summary>Quiet hours in UK time; a window that crosses midnight (22:00 to 07:00) works.</summary>
    public static bool InQuietHours(TimeOnly? from, TimeOnly? until, DateTime nowUtc)
    {
        if (from is not { } f || until is not { } u || f == u) return false;
        var now = TimeOnly.FromDateTime(Uk.Local(nowUtc));
        return f < u ? now >= f && now < u : now >= f || now < u;
    }

    /// <summary>
    /// Whether an alert can go now on one channel. Instant: once the message has waited, at most one per conversation
    /// per gap. Hourly and daily: a digest once the hour or day since the last one has passed. Off: never.
    /// </summary>
    public static bool AlertDue(string frequency, DateTime? lastSentUtc, DateTime nowUtc, int gapMinutes) => frequency switch
    {
        "instant" => lastSentUtc is null || nowUtc - lastSentUtc.Value >= TimeSpan.FromMinutes(gapMinutes),
        "hourly" => lastSentUtc is null || nowUtc - lastSentUtc.Value >= TimeSpan.FromHours(1),
        "daily" => lastSentUtc is null || nowUtc - lastSentUtc.Value >= TimeSpan.FromHours(24),
        _ => false,
    };

    public static readonly (string Key, string Label)[] Frequencies =
    [
        ("instant", "Straight away"), ("hourly", "An hourly round-up"), ("daily", "A daily round-up"), ("off", "Off"),
    ];

    public static string FrequencyLabel(string key) => Frequencies.FirstOrDefault(f => f.Key == key).Label ?? key;

    /// <summary>Working hours for the average reply time: Monday to Friday, 9:00 to 17:30 UK time.</summary>
    public static readonly TimeOnly DayStart = new(9, 0);
    public static readonly TimeOnly DayEnd = new(17, 30);

    /// <summary>Working hours between two moments (weekends and evenings don't count).</summary>
    public static double WorkingHoursBetween(DateTime startUtc, DateTime endUtc)
    {
        if (endUtc <= startUtc) return 0;
        var start = Uk.Local(startUtc);
        var end = Uk.Local(endUtc);
        double total = 0;
        for (var day = start.Date; day <= end.Date; day = day.AddDays(1))
        {
            if (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            var open = day + DayStart.ToTimeSpan();
            var close = day + DayEnd.ToTimeSpan();
            var from = start > open ? start : open;
            var to = end < close ? end : close;
            if (to > from) total += (to - from).TotalHours;
        }
        return total;
    }

    public static decimal? Median(IReadOnlyList<double> values)
    {
        if (values.Count == 0) return null;
        var s = values.OrderBy(v => v).ToList();
        var m = s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2;
        return Math.Round((decimal)m, 2);
    }

    /// <summary>"Usually replies within 3 hours": rounded up to a whole hour, under an hour said as such.</summary>
    public static string ReplyTimeText(decimal hours) =>
        hours < 1 ? "Usually replies within an hour" : $"Usually replies within {Math.Ceiling(hours):0} hours";

    /// <summary>Report reasons (11.6): only abuse, threats and illegal content; business disagreements aren't moderated.</summary>
    public static readonly (string Key, string Label)[] ReportReasons =
    [
        ("abusive", "Abusive"), ("threatening", "Threatening"), ("illegal", "Illegal content"),
    ];
}

/// <summary>UK time for anything people read or set (quiet hours, away dates).</summary>
public static class Uk
{
    private static readonly TimeZoneInfo London = TimeZoneInfo.FindSystemTimeZoneById("Europe/London");

    public static DateTime Local(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), London);

    public static DateOnly Today(DateTime utc) => DateOnly.FromDateTime(Local(utc));
}

/// <summary>
/// A plain text PDF (Helvetica, A4, wrapped lines, page numbers) for exporting a conversation (11.7). Small on purpose:
/// no fonts to embed and no third-party licence; characters outside Windows-1252 print as "?".
/// </summary>
public sealed class SimplePdf
{
    private readonly List<(string Text, bool Bold, double Size, double Gap)> _lines = [];

    public void Heading(string text) => Add(text, true, 14, 10);
    public void Bold(string text) => Add(text, true, 10, 6);
    public void Text(string text) => Add(text, false, 10, 2);
    public void Small(string text) => Add(text, false, 8.5, 2);
    public void Space() => _lines.Add(("", false, 10, 4));

    private void Add(string text, bool bold, double size, double gap)
    {
        var maxChars = (int)(480 / (size * 0.5));
        foreach (var para in (text ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            var words = para.Split(' ');
            var line = new StringBuilder();
            foreach (var w in words)
            {
                var word = w;
                while (word.Length > maxChars) { if (line.Length > 0) { _lines.Add((line.ToString(), bold, size, 0)); line.Clear(); } _lines.Add((word[..maxChars], bold, size, 0)); word = word[maxChars..]; }
                if (line.Length + word.Length + 1 > maxChars && line.Length > 0) { _lines.Add((line.ToString(), bold, size, 0)); line.Clear(); }
                if (line.Length > 0) line.Append(' ');
                line.Append(word);
            }
            _lines.Add((line.ToString(), bold, size, 0));
        }
        if (_lines.Count > 0) _lines[^1] = (_lines[^1].Text, _lines[^1].Bold, _lines[^1].Size, gap);
    }

    public byte[] ToBytes(string footer)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var win = Encoding.GetEncoding(1252, new EncoderReplacementFallback("?"), DecoderFallback.ReplacementFallback);
        const double top = 800, bottom = 60, left = 56;
        var pages = new List<StringBuilder>();
        var page = new StringBuilder();
        var y = top;
        foreach (var (text, bold, size, gap) in _lines)
        {
            var h = size * 1.35;
            if (y - h < bottom) { pages.Add(page); page = new StringBuilder(); y = top; }
            y -= h;
            if (text.Length > 0)
                page.Append($"BT /{(bold ? "F2" : "F1")} {size:0.#} Tf {left} {y:0.##} Td ({Escape(text)}) Tj ET\n");
            y -= gap;
        }
        pages.Add(page);

        var objects = new List<byte[]>();
        int Reserve() { objects.Add([]); return objects.Count; }
        void Set(int n, string body) => objects[n - 1] = win.GetBytes(body);
        var catalog = Reserve(); var pagesObj = Reserve(); var f1 = Reserve(); var f2 = Reserve();
        Set(f1, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        Set(f2, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>");
        var kids = new List<int>();
        for (var i = 0; i < pages.Count; i++)
        {
            var content = pages[i] + $"BT /F1 8 Tf {left} 30 Td ({Escape($"{footer} · page {i + 1} of {pages.Count}")}) Tj ET\n";
            var bytes = win.GetBytes(content);
            var stream = Reserve();
            objects[stream - 1] = [.. win.GetBytes($"<< /Length {bytes.Length} >>\nstream\n"), .. bytes, .. win.GetBytes("\nendstream")];
            var p = Reserve();
            Set(p, $"<< /Type /Page /Parent {pagesObj} 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 {f1} 0 R /F2 {f2} 0 R >> >> /Contents {stream} 0 R >>");
            kids.Add(p);
        }
        Set(pagesObj, $"<< /Type /Pages /Kids [{string.Join(' ', kids.Select(k => $"{k} 0 R"))}] /Count {kids.Count} >>");
        Set(catalog, $"<< /Type /Catalog /Pages {pagesObj} 0 R >>");

        using var ms = new MemoryStream();
        void W(string s) { var b = win.GetBytes(s); ms.Write(b, 0, b.Length); }
        W("%PDF-1.4\n%\u00e2\u00e3\u00cf\u00d3\n");
        var offsets = new List<long>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(ms.Position);
            W($"{i + 1} 0 obj\n");
            ms.Write(objects[i], 0, objects[i].Length);
            W("\nendobj\n");
        }
        var xref = ms.Position;
        W($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) W($"{o:0000000000} 00000 n \n");
        W($"trailer\n<< /Size {objects.Count + 1} /Root {catalog} 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return ms.ToArray();

        static string Escape(string s) => s.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)").Replace("\t", "    ");
    }
}
