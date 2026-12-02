using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EcordiaAssess.Data;

/// <summary>
/// Where the national registers come from and which fields to read (Registers section). The addresses and column
/// names are settings because the published feeds change: check them against the live feeds before switching on.
/// </summary>
public sealed class RegisterFeedOptions
{
    public const string Section = "Registers";

    /// <summary>Run the nightly routines (they also run from Platform › Registers by hand).</summary>
    public bool Enabled { get; set; }
    public int EveryHours { get; set; } = 20;
    public StandardsFeed Standards { get; set; } = new();
    public LarsFeed Lars { get; set; } = new();
    public OfqualFeed Ofqual { get; set; } = new();

    /// <summary>Skills England's apprenticeship standards (JSON): one object per standard version.</summary>
    public sealed class StandardsFeed
    {
        public string? Url { get; set; }
        /// <summary>The property holding the list, if the JSON isn't a plain array.</summary>
        public string? ListProperty { get; set; }
        public string Reference { get; set; } = "referenceNumber";
        public string Title { get; set; } = "title";
        public string Level { get; set; } = "level";
        public string Version { get; set; } = "version";
        public string Status { get; set; } = "status";
    }

    /// <summary>LARS learning aims: a CSV, or a zip holding one (CsvFile).</summary>
    public sealed class LarsFeed
    {
        public string? Url { get; set; }
        public string CsvFile { get; set; } = "LearningDelivery.csv";
        public string Code { get; set; } = "LearnAimRef";
        public string Title { get; set; } = "LearnAimRefTitle";
        public string Level { get; set; } = "NotionalNVQLevelv2";
        public string AwardingBody { get; set; } = "AwardOrgCode";
        public string SectorSubjectArea { get; set; } = "SectorSubjectAreaTier2";
        public string OperationalStart { get; set; } = "EffectiveFrom";
        /// <summary>If LARS holds the regulation start date, its column: then the Ofqual feed isn't needed.</summary>
        public string? RegulationStart { get; set; }
        /// <summary>The qualification number column; empty: the aim reference (for regulated aims it is the number without slashes).</summary>
        public string? QualificationNumber { get; set; }
    }

    /// <summary>Ofqual Register of Regulated Qualifications (CSV), for regulation start dates when LARS doesn't hold them.</summary>
    public sealed class OfqualFeed
    {
        public string? Url { get; set; }
        public string QualificationNumber { get; set; } = "Qualification Number";
        public string RegulationStart { get; set; } = "Regulation Start Date";
    }
}

/// <summary>
/// The nightly routines that keep the standards and learning aims lists up to date (launch incentives, spec 5).
/// Each run adds new entries, updates changed ones and counts those no longer in the feed as withdrawn, but never
/// removes anything, so profiles and bookings are never affected. A run that fails keeps the last good copy, is
/// logged, and alerts Ecordia.
/// </summary>
public sealed class RegisterSyncService(AssessDb db, IHttpClientFactory http, IOptions<RegisterFeedOptions> options, Notifier notify, ILogger<RegisterSyncService> log)
{
    private RegisterFeedOptions O => options.Value;

    public sealed record Row(string Code, string Title, string? Level, string? Version = null, string? Status = null, string? AwardingBody = null,
        string? Sector = null, string? QualificationNumber = null, DateOnly? OperationalStart = null, DateOnly? RegulationStart = null);

    /// <summary>The nightly check: runs each kind whose last run is older than EveryHours.</summary>
    public async Task RunDueAsync(CancellationToken ct)
    {
        if (!O.Enabled) return;
        using var _ = DbScope.Use(DbScope.ForPlatform());
        foreach (var kind in new[] { "standard", "aim" })
        {
            if (kind == "standard" && string.IsNullOrWhiteSpace(O.Standards.Url)) continue;
            if (kind == "aim" && string.IsNullOrWhiteSpace(O.Lars.Url)) continue;
            var last = await db.RegisterSyncs.AsNoTracking().Where(s => s.Kind == kind).OrderByDescending(s => s.StartedUtc).Select(s => (DateTime?)s.StartedUtc).FirstOrDefaultAsync(ct);
            if (last is null || last < DateTime.UtcNow.AddHours(-O.EveryHours)) await RunAsync(kind, "nightly routine", ct);
        }
    }

    public async Task<RegisterSync> RunAsync(string kind, string by, CancellationToken ct)
    {
        if (kind is not ("standard" or "aim")) throw ApiProblem.Invalid("Choose standards or learning aims.");
        using var _ = DbScope.Use(DbScope.ForPlatform());
        var run = new RegisterSync { Id = Guid.CreateVersion7(), Kind = kind, StartedUtc = DateTime.UtcNow, Status = "running", RunBy = by };
        db.RegisterSyncs.Add(run);
        await db.SaveChangesAsync(ct);
        try
        {
            var rows = kind == "standard" ? await ReadStandardsAsync(ct) : await ReadAimsAsync(ct);
            if (rows.Count == 0) throw new InvalidDataException("The feed had no entries.");
            (run.Added, run.Changed, run.Withdrawn) = await MergeAsync(kind, rows, ct);
            run.Status = "ok";
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            db.ChangeTracker.Clear();
            run = await db.RegisterSyncs.FirstAsync(s => s.Id == run.Id, ct);
            run.Status = "failed";
            run.Error = e.Message.Length > 900 ? e.Message[..900] : e.Message;
            log.LogError(e, "Register routine for {Kind} failed", kind);
            await notify.ToEcordiaAsync($"Ecordia Assess: the {(kind == "standard" ? "standards" : "learning aims")} update failed",
                $"<p>The {(kind == "standard" ? "apprenticeship standards" : "learning aims")} routine failed: {EmailHtml.E(run.Error)}. The last good copy is still in use.</p>", "/Platform/Registers", ct);
        }
        run.FinishedUtc = DateTime.UtcNow;
        Audit.Add(db, "system", by, "register.sync_" + run.Status, "register", kind, $"{run.Added} added, {run.Changed} changed, {run.Withdrawn} withdrawn{(run.Error is null ? "" : ": " + run.Error)}");
        await db.SaveChangesAsync(ct);
        return run;
    }

    private async Task<byte[]> GetAsync(string url, CancellationToken ct)
    {
        using var res = await http.CreateClient("registers").GetAsync(url, ct);
        if (!res.IsSuccessStatusCode) throw new HttpRequestException($"{url} answered {(int)res.StatusCode}.");
        return await res.Content.ReadAsByteArrayAsync(ct);
    }

    // ---- Skills England standards ----

    public async Task<List<Row>> ReadStandardsAsync(CancellationToken ct) => ParseStandards(Encoding.UTF8.GetString(await GetAsync(O.Standards.Url!, ct)), O.Standards);

    public static List<Row> ParseStandards(string json, RegisterFeedOptions.StandardsFeed f)
    {
        using var doc = JsonDocument.Parse(json);
        var list = doc.RootElement;
        if (list.ValueKind == JsonValueKind.Object && f.ListProperty is { Length: > 0 } p) list = Prop(list, p) ?? throw new InvalidDataException($"No '{p}' list in the standards feed.");
        if (list.ValueKind != JsonValueKind.Array) throw new InvalidDataException("The standards feed isn't a list.");
        var rows = new Dictionary<string, Row>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in list.EnumerateArray())
        {
            var code = Text(item, f.Reference)?.Trim().ToUpperInvariant();
            var title = Text(item, f.Title)?.Trim();
            if (string.IsNullOrEmpty(code) || code.Length > 20 || string.IsNullOrEmpty(title)) continue;
            var row = new Row(code, Cut(title, 300), Text(item, f.Level), Text(item, f.Version), Text(item, f.Status));
            // Several versions of one standard: keep the latest.
            if (!rows.TryGetValue(code, out var had) || VersionNumber(row.Version) >= VersionNumber(had.Version)) rows[code] = row;
        }
        return [.. rows.Values];
    }

    private static decimal VersionNumber(string? v) => decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : 0;

    private static JsonElement? Prop(JsonElement e, string name)
    {
        foreach (var p in e.EnumerateObject()) if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p.Value;
        return null;
    }

    private static string? Text(JsonElement e, string name) => Prop(e, name) is { } v
        ? v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Number => v.GetRawText(), JsonValueKind.Null => null, _ => v.GetRawText() }
        : null;

    // ---- LARS learning aims (+ Ofqual regulation start dates) ----

    public async Task<List<Row>> ReadAimsAsync(CancellationToken ct)
    {
        var bytes = await GetAsync(O.Lars.Url!, ct);
        var csv = bytes.Length > 1 && bytes[0] == 'P' && bytes[1] == 'K' ? FromZip(bytes, O.Lars.CsvFile) : Encoding.UTF8.GetString(bytes);
        var rows = ParseLars(csv, O.Lars, out var larsHasRegulation);
        if (!larsHasRegulation && !string.IsNullOrWhiteSpace(O.Ofqual.Url))
        {
            var dates = ParseOfqual(Encoding.UTF8.GetString(await GetAsync(O.Ofqual.Url!, ct)), O.Ofqual);
            rows = rows.Select(r => r.QualificationNumber is { } q && dates.TryGetValue(Qan(q), out var d) ? r with { RegulationStart = d } : r).ToList();
        }
        return rows;
    }

    private static string FromZip(byte[] bytes, string file)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        var entry = zip.Entries.FirstOrDefault(e => e.Name.Equals(file, StringComparison.OrdinalIgnoreCase))
            ?? zip.Entries.FirstOrDefault(e => e.Name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException($"No {file} in the LARS download.");
        using var reader = new StreamReader(entry.Open());
        return reader.ReadToEnd();
    }

    /// <summary>The qualification number in one form: no slashes or spaces, upper case (603/1234/5 = 60312345).</summary>
    public static string Qan(string q) => new string(q.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();

    public static List<Row> ParseLars(string csv, RegisterFeedOptions.LarsFeed f, out bool hasRegulationColumn)
    {
        var lines = csv.Replace("\r\n", "\n").Split('\n');
        var head = Csv.SplitLine(lines[0].TrimStart('﻿'));
        int Col(string? name) => name is null ? -1 : head.FindIndex(h => string.Equals(h.Trim(), name, StringComparison.OrdinalIgnoreCase));
        int code = Col(f.Code), title = Col(f.Title), level = Col(f.Level), body = Col(f.AwardingBody), sector = Col(f.SectorSubjectArea),
            op = Col(f.OperationalStart), reg = Col(f.RegulationStart), qan = Col(f.QualificationNumber);
        if (code < 0 || title < 0) throw new InvalidDataException($"The LARS file has no '{f.Code}' or '{f.Title}' column.");
        hasRegulationColumn = reg >= 0;
        var rows = new Dictionary<string, Row>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var c = Csv.SplitLine(line);
            string? At(int i) => i >= 0 && i < c.Count && !string.IsNullOrWhiteSpace(c[i]) ? c[i].Trim() : null;
            var aim = At(code)?.ToUpperInvariant();
            var name = At(title);
            if (aim is null || aim.Length > 20 || name is null) continue;
            var opStart = Date(At(op));
            // LARS can hold several rows per aim (one per validity period): keep the earliest operational start.
            if (rows.TryGetValue(aim, out var had) && had.OperationalStart is { } h && (opStart is null || h <= opStart)) continue;
            rows[aim] = new Row(aim, Cut(name, 300), At(level), null, null, At(body), At(sector), At(qan) ?? aim, opStart, Date(At(reg)));
        }
        return [.. rows.Values];
    }

    public static Dictionary<string, DateOnly> ParseOfqual(string csv, RegisterFeedOptions.OfqualFeed f)
    {
        var lines = csv.Replace("\r\n", "\n").Split('\n');
        var head = Csv.SplitLine(lines[0].TrimStart('﻿'));
        int q = head.FindIndex(h => string.Equals(h.Trim(), f.QualificationNumber, StringComparison.OrdinalIgnoreCase));
        int r = head.FindIndex(h => string.Equals(h.Trim(), f.RegulationStart, StringComparison.OrdinalIgnoreCase));
        if (q < 0 || r < 0) throw new InvalidDataException($"The Ofqual file has no '{f.QualificationNumber}' or '{f.RegulationStart}' column.");
        var map = new Dictionary<string, DateOnly>();
        foreach (var line in lines.Skip(1))
        {
            var c = Csv.SplitLine(line);
            if (c.Count <= Math.Max(q, r) || Date(c[r]) is not { } d || string.IsNullOrWhiteSpace(c[q])) continue;
            map[Qan(c[q])] = d;
        }
        return map;
    }

    private static readonly string[] DateFormats = ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd HH:mm:ss", "dd/MM/yyyy HH:mm:ss", "dd-MMM-yyyy", "yyyyMMdd"];

    public static DateOnly? Date(string? s) =>
        s is null ? null : DateTime.TryParseExact(s.Trim(), DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? DateOnly.FromDateTime(d) : null;

    private static string Cut(string s, int max) => s.Length > max ? s[..max] : s;

    // ---- Merging: add and update; never remove ----

    private async Task<(int Added, int Changed, int Withdrawn)> MergeAsync(string kind, List<Row> rows, CancellationToken ct)
    {
        var existing = await db.Register.Where(r => r.Kind == kind).ToDictionaryAsync(r => r.Code, StringComparer.OrdinalIgnoreCase, ct);
        int added = 0, changed = 0, withdrawn = 0;
        var now = DateTime.UtcNow;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in rows)
        {
            seen.Add(r.Code);
            if (!existing.TryGetValue(r.Code, out var e))
            {
                db.Register.Add(new RegisterEntry
                {
                    Kind = kind, Code = r.Code, Title = r.Title, Level = r.Level, Version = r.Version, Status = r.Status, AwardingBody = r.AwardingBody,
                    SectorSubjectArea = r.Sector, QualificationNumber = r.QualificationNumber, OperationalStartDate = r.OperationalStart,
                    RegulationStartDate = r.RegulationStart, UpdatedUtc = now,
                });
                added++;
                continue;
            }
            if (e.Title != r.Title || e.Level != r.Level || e.Version != r.Version || e.Status != r.Status || e.AwardingBody != r.AwardingBody
                || e.SectorSubjectArea != r.Sector || e.QualificationNumber != r.QualificationNumber || e.OperationalStartDate != r.OperationalStart
                || e.RegulationStartDate != r.RegulationStart || e.Retired)
            {
                (e.Title, e.Level, e.Version, e.Status, e.AwardingBody, e.SectorSubjectArea, e.QualificationNumber, e.OperationalStartDate, e.RegulationStartDate)
                    = (r.Title, r.Level, r.Version, r.Status, r.AwardingBody, r.Sector, r.QualificationNumber, r.OperationalStart, r.RegulationStart);
                e.Retired = false;
                e.UpdatedUtc = now;
                changed++;
            }
        }
        foreach (var e in existing.Values.Where(e => !seen.Contains(e.Code) && !e.Retired))
        {
            e.Retired = true;   // counted as withdrawn; still selectable, nothing removed
            e.UpdatedUtc = now;
            withdrawn++;
        }
        await db.SaveChangesAsync(ct);
        return (added, changed, withdrawn);
    }
}
