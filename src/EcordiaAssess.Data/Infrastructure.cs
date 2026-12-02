using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using EcordiaAssess.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EcordiaAssess.Data;

/// <summary>A problem to show the person (portal) or return as RFC 7807 (API).</summary>
public sealed class ApiProblem(int status, string title, string? detail = null) : Exception(detail ?? title)
{
    public int Status { get; } = status;
    public string Title { get; } = title;
    public string? Detail { get; } = detail;

    public static ApiProblem NotFound(string what = "That item") => new(404, "Not found", $"{what} wasn't found.");
    public static ApiProblem Invalid(string detail) => new(400, "Check your answers", detail);
    public static ApiProblem Conflict(string detail) => new(409, "Not possible now", detail);
    public static ApiProblem Forbidden(string detail) => new(403, "Not allowed", detail);
}

public static class Secrets
{
    public static string NewToken(int bytes = 32) => Base64Url(RandomNumberGenerator.GetBytes(bytes));

    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    /// <summary>Six digits, for codes people type.</summary>
    public static string NewCode() => RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("000000");

    public static string Hmac(string secret, string data) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(data))).ToLowerInvariant();

    public static bool SameHex(string a, string b) =>
        a.Length == b.Length && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(a), Encoding.ASCII.GetBytes(b));

    private static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string NormaliseEmail(string email) => email.Trim().ToLowerInvariant();
}

public static class Audit
{
    public static void Add(AssessDb db, string actorType, string actor, string action, string? targetType = null, string? targetId = null, string? details = null, string? ip = null) =>
        db.AuditLogs.Add(new AuditLog
        {
            ActorType = actorType, Actor = actor, Action = action, TargetType = targetType, TargetId = targetId,
            Details = details is { Length: > 2000 } ? details[..2000] : details, Ip = ip, CreatedUtc = DateTime.UtcNow,
        });
}

// ---------------------------------------------------------------------------------------------------------------
// Email
// ---------------------------------------------------------------------------------------------------------------

public sealed record EmailMessage(string To, string Subject, string Html, string? Link = null, string? ReplyTo = null);

public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken ct = default);
}

public sealed class EmailOptions
{
    public string From { get; set; } = "noreply@ecordia.co.uk";
    public string FromName { get; set; } = "Ecordia Assess";
    public string? SendGridApiKey { get; set; }
    /// <summary>Development: emails are written here as .html files instead of being sent.</summary>
    public string? DevFolder { get; set; }
}

/// <summary>Development copies write each email to the dev-emails folder (sign-in links are also logged).</summary>
public sealed class DevFolderEmailSender(IOptions<EmailOptions> options, ILogger<DevFolderEmailSender> log) : IEmailSender
{
    public async Task SendAsync(EmailMessage m, CancellationToken ct = default)
    {
        var folder = Path.GetFullPath(options.Value.DevFolder ?? "dev-emails");
        Directory.CreateDirectory(folder);
        var safe = new string(m.To.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
        var file = Path.Combine(folder, $"{DateTime.UtcNow:yyyyMMdd-HHmmssfff}-{safe}.html");
        await File.WriteAllTextAsync(file, $"<!-- To: {m.To} -->\n<!-- Subject: {m.Subject} -->\n{(m.Link is null ? "" : $"<!-- Link: {m.Link} -->\n")}{(m.ReplyTo is null ? "" : $"<!-- Reply-To: {m.ReplyTo} -->\n")}{m.Html}", ct);
        log.LogInformation("Email to {To}: {Subject} {Link}", m.To, m.Subject, m.Link);
    }
}

public sealed class SendGridEmailSender(HttpClient http, IOptions<EmailOptions> options) : IEmailSender
{
    public async Task SendAsync(EmailMessage m, CancellationToken ct = default)
    {
        var o = options.Value;
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.sendgrid.com/v3/mail/send")
        {
            Content = JsonContent.Create(new
            {
                personalizations = new[] { new { to = new[] { new { email = m.To } } } },
                from = new { email = o.From, name = o.FromName },
                reply_to = m.ReplyTo is null ? null : new { email = m.ReplyTo },
                subject = m.Subject,
                content = new[] { new { type = "text/html", value = m.Html } },
            }),
        };
        req.Headers.Authorization = new("Bearer", o.SendGridApiKey);
        using var res = await http.SendAsync(req, ct);
        res.EnsureSuccessStatusCode();
    }
}

/// <summary>The plain look every email shares.</summary>
public static class EmailHtml
{
    public static string Wrap(string bodyHtml) =>
        $"""<div style="font-family:system-ui,-apple-system,Segoe UI,sans-serif;font-size:16px;line-height:1.5;color:#1b1f3b;max-width:600px">{bodyHtml}<p style="color:#555;font-size:14px;margin-top:24px">Ecordia Assess · the freelance assessor marketplace from Ecordia</p></div>""";

    public static string Button(string href, string text) =>
        $"""<p><a href="{href}" style="display:inline-block;background:#1f5f7a;color:#fff;padding:10px 18px;border-radius:6px;text-decoration:none;font-weight:600">{System.Net.WebUtility.HtmlEncode(text)}</a></p>""";

    public static string E(string? s) => System.Net.WebUtility.HtmlEncode(s ?? "");
}

// ---------------------------------------------------------------------------------------------------------------
// Settings (booking fee, time limits) — system admins change them on Platform › Prices and fees
// ---------------------------------------------------------------------------------------------------------------

public sealed class SettingsService(AssessDb db)
{
    public const string FeePercent = "fee.percent";
    public const string FeeMinimum = "fee.minimum_pence";
    public const string RespondHours = "time.respond_hours";
    public const string ReviewDays = "time.review_working_days";
    public const string FixDays = "time.fix_working_days";
    public const string RenewalYearDays = "renewal.reminder_days_year";
    public const string RenewalMonthDays = "renewal.reminder_days_month";
    public const string ComplianceDays = "compliance.reminder_days";
    public const string DisputeFee = "dispute.fee_pence";
    public const string DisputeWindowDays = "time.dispute_window_working_days";
    public const string ReviewerAcceptHours = "time.reviewer_accept_hours";
    public const string ReviewerDecideDays = "time.reviewer_decide_working_days";
    public const string FreePeriodMonths = "incentive.free_period_months";
    public const string FreePeriodReminderDays = "incentive.free_period_reminder_days";
    public const string ReferralMonthsMonthly = "referral.reward_months_month";
    public const string ReferralMonthsYearly = "referral.reward_months_year";
    public const string ReferralCap = "referral.cap";
    public const string FreeBookings = "centre.free_bookings";
    public const string FreeBookingsDays = "centre.free_bookings_days";
    public const string LaunchDate = "marketplace.launch_date";

    public async Task<Dictionary<string, string>> AllAsync(CancellationToken ct = default) =>
        await db.Settings.AsNoTracking().ToDictionaryAsync(s => s.Key, s => s.Value, ct);

    public async Task<FeeSettings> FeeAsync(CancellationToken ct = default)
    {
        var all = await AllAsync(ct);
        return new FeeSettings(Dec(all, FeePercent, FeeSettings.Default.Percent), Int(all, FeeMinimum, FeeSettings.Default.MinimumPence));
    }

    public async Task<TimeLimits> TimesAsync(CancellationToken ct = default)
    {
        var all = await AllAsync(ct);
        return new TimeLimits(Int(all, RespondHours, 48), Int(all, ReviewDays, 3), Int(all, FixDays, 5));
    }

    public async Task<int> IntAsync(string key, int fallback, CancellationToken ct = default) => Int(await AllAsync(ct), key, fallback);

    public async Task SetAsync(string key, string value, string by, CancellationToken ct = default)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct);
        if (row is null) db.Settings.Add(row = new Setting { Key = key });
        if (row.Value == value) return;
        Audit.Add(db, "platform", by, "setting.changed", "setting", key, $"{row.Value} -> {value}");
        row.Value = value;
        row.UpdatedUtc = DateTime.UtcNow;
        row.UpdatedBy = by;
    }

    private static int Int(Dictionary<string, string> all, string key, int fallback) =>
        all.TryGetValue(key, out var v) && int.TryParse(v, out var i) ? i : fallback;

    private static decimal Dec(Dictionary<string, string> all, string key, decimal fallback) =>
        all.TryGetValue(key, out var v) && decimal.TryParse(v, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : fallback;
}

// ---------------------------------------------------------------------------------------------------------------
// Files (certificates, compliance documents, receipts, guidance). Never learner evidence.
// ---------------------------------------------------------------------------------------------------------------

public sealed record Upload(string FileName, string ContentType, byte[] Bytes);

public static class Files
{
    public const int MaxBytes = 10 * 1024 * 1024;   // documents 10 MB (Ecordia's photo/document rule)

    private static readonly Dictionary<string, string> Allowed = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".png"] = "image/png",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".doc"] = "application/msword", [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
    };

    public static string AllowedList => "PDF, Word, Excel, JPEG or PNG";
    public static string Accept => string.Join(',', Allowed.Keys);

    public static StoredFile Store(AssessDb db, Upload u, Guid? assessorId, Guid? centreId)
    {
        if (u.Bytes.Length == 0) throw ApiProblem.Invalid("That file is empty.");
        if (u.Bytes.Length > MaxBytes) throw ApiProblem.Invalid("Files can be up to 10 MB.");
        var ext = Path.GetExtension(u.FileName);
        if (!Allowed.TryGetValue(ext, out var type)) throw ApiProblem.Invalid($"Upload a {AllowedList} file.");
        var f = new StoredFile
        {
            Id = Guid.CreateVersion7(), AssessorId = assessorId, CentreId = centreId,
            FileName = Path.GetFileName(u.FileName).Length > 200 ? Path.GetFileName(u.FileName)[..200] : Path.GetFileName(u.FileName),
            ContentType = type, Size = u.Bytes.Length, Sha256 = Convert.ToHexString(SHA256.HashData(u.Bytes)).ToLowerInvariant(),
            Bytes = u.Bytes, CreatedUtc = DateTime.UtcNow,
        };
        db.Files.Add(f);
        return f;
    }
}

/// <summary>One copy of a job at a time across servers (old and new run side by side during an update).</summary>
public static class JobLock
{
    public static async Task<bool> TryTakeAsync(AssessDb db, string name, TimeSpan hold, CancellationToken ct)
    {
        var holder = Environment.MachineName + ":" + Environment.ProcessId;
        var until = DateTime.UtcNow.Add(hold);
        var taken = await db.Database.ExecuteSqlInterpolatedAsync($"""
            MERGE asm.JobLock WITH (HOLDLOCK) AS t
            USING (SELECT {name} AS Name) AS s ON t.Name = s.Name
            WHEN MATCHED AND (t.UntilUtc < SYSUTCDATETIME() OR t.Holder = {holder}) THEN UPDATE SET Holder = {holder}, UntilUtc = {until}
            WHEN NOT MATCHED THEN INSERT (Name, Holder, UntilUtc) VALUES ({name}, {holder}, {until});
            """, ct);
        return taken > 0;
    }

    /// <summary>Lets the next run (on any server) take the lock straight away.</summary>
    public static Task ReleaseAsync(AssessDb db, string name, CancellationToken ct)
    {
        var holder = Environment.MachineName + ":" + Environment.ProcessId;
        return db.Database.ExecuteSqlInterpolatedAsync($"UPDATE asm.JobLock SET UntilUtc = SYSUTCDATETIME() WHERE Name = {name} AND Holder = {holder}", ct);
    }
}

public sealed class SiteOptions
{
    /// <summary>The portal people use (sign-in links, emails).</summary>
    public string PortalUrl { get; set; } = "http://localhost:5290";
    /// <summary>The partner API.</summary>
    public string ApiUrl { get; set; } = "http://localhost:5280";
    /// <summary>Ecordia's platform team: sign-in addresses that get the Platform pages.</summary>
    public string[] PlatformAdminEmails { get; set; } = [];
    /// <summary>Who at Ecordia is told about sign-ups, problem reports and failed payments.</summary>
    public string NotifyEmail { get; set; } = "support@ecordia.co.uk";

    public bool IsPlatformAdmin(string email) => PlatformAdminEmails.Any(e => string.Equals(e.Trim(), email.Trim(), StringComparison.OrdinalIgnoreCase));
}
