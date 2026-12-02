using EcordiaAssess.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EcordiaAssess.Data;

/// <summary>
/// Emails about bookings, subscriptions and compliance. A failed email never stops the work it's about (it's logged).
/// Every email links to the page it's about.
/// </summary>
public sealed class Notifier(AssessDb db, IEmailSender email, IOptions<SiteOptions> site, ILogger<Notifier> log)
{
    private string Portal => site.Value.PortalUrl.TrimEnd('/');
    private static string E(string? s) => EmailHtml.E(s);

    public async Task SendAsync(string to, string subject, string bodyHtml, string? link = null, string? linkText = null, CancellationToken ct = default)
    {
        try
        {
            var html = EmailHtml.Wrap(bodyHtml + (link is null ? "" : EmailHtml.Button(link, linkText ?? "Open Ecordia Assess")));
            await email.SendAsync(new EmailMessage(to, subject, html, link), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogError(e, "Email to {To} failed: {Subject}", to, subject);
        }
    }

    private async Task<string?> AssessorEmailAsync(Guid assessorId, CancellationToken ct) =>
        await (from a in db.Assessors.AsNoTracking() join acc in db.Accounts.AsNoTracking() on a.AccountId equals acc.Id
               where a.Id == assessorId select acc.Email).FirstOrDefaultAsync(ct);

    /// <summary>The person who asked for the booking, or the centre's admins when it came from a partner.</summary>
    private async Task<List<string>> CentreEmailsAsync(Booking b, CancellationToken ct)
    {
        if (b.RequestedBy is { } accountId && await db.Accounts.AsNoTracking().Where(a => a.Id == accountId).Select(a => a.Email).FirstOrDefaultAsync(ct) is { } e)
            return [e];
        return await (from u in db.CentreUsers.AsNoTracking() join a in db.Accounts.AsNoTracking() on u.AccountId equals a.Id
                      where u.CentreId == b.CentreId && u.Status == "active" && u.Role == CentreRoles.Admin select a.Email).ToListAsync(ct);
    }

    public async Task ToAssessorAsync(Booking b, string subject, string body, CancellationToken ct = default)
    {
        if (await AssessorEmailAsync(b.AssessorId, ct) is { } to)
            await SendAsync(to, $"{subject} ({b.Reference})", $"<p>{body}</p><p><strong>{E(b.Title)}</strong></p>", $"{Portal}/Assessor/Jobs/{b.Id}", "Open the booking", ct);
    }

    public async Task ToCentreAsync(Booking b, string subject, string body, CancellationToken ct = default)
    {
        foreach (var to in await CentreEmailsAsync(b, ct))
            await SendAsync(to, $"{subject} ({b.Reference})", $"<p>{body}</p><p><strong>{E(b.Title)}</strong></p>", $"{Portal}/Centre/Bookings/{b.Id}", "Open the booking", ct);
    }

    public async Task ToAssessorAccountAsync(Guid assessorId, string subject, string bodyHtml, string path, string linkText, CancellationToken ct = default)
    {
        if (await AssessorEmailAsync(assessorId, ct) is { } to)
            await SendAsync(to, subject, bodyHtml, $"{Portal}{path}", linkText, ct);
    }

    public Task ToEcordiaAsync(string subject, string bodyHtml, string path, CancellationToken ct = default) =>
        SendAsync(site.Value.NotifyEmail, subject, bodyHtml, $"{Portal}{path}", "Open the platform page", ct);

    public static string Money(int pence) => Core.Money.Format(pence);
}
