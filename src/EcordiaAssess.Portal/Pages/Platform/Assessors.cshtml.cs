using EcordiaAssess.Core;
using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Pages.Platform;

/// <summary>Who has a listing and how they pay; switch it on for someone paying another way; suspend a badge or profile.</summary>
public sealed class PlatformAssessorsModel(AssessDb db, PlatformService platform) : PlatformPage(db)
{
    public string Show { get; private set; } = "all";
    public string? Q { get; private set; }
    public List<(Data.Assessor Assessor, string Email, int Jobs)> List { get; private set; } = [];
    public Data.Assessor? Selected { get; private set; }
    public string? SelectedEmail { get; private set; }

    public async Task OnGetAsync(string? show, string? q, Guid? id, CancellationToken ct)
    {
        Show = show ?? "all";
        Q = q;
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now);
        var query = from a in Db.Assessors.AsNoTracking() join acc in Db.Accounts.AsNoTracking() on a.AccountId equals acc.Id select new { a, acc.Email };
        query = Show switch
        {
            "listed" => query.Where(x => x.a.Status == AssessorStatus.Listed && ((x.a.PaidUntilUtc != null && x.a.PaidUntilUtc > now) || (x.a.ArrangedUntil != null && x.a.ArrangedUntil >= today))),
            "unpaid" => query.Where(x => x.a.Status == AssessorStatus.Unpaid || x.a.Status == AssessorStatus.Ended),
            "verified" => query.Where(x => x.a.VerifiedUtc != null),
            "suspended" => query.Where(x => x.a.Status == AssessorStatus.Suspended || x.a.BadgeSuspendedUtc != null),
            _ => query,
        };
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.a.DisplayName.Contains(q) || x.Email.Contains(q));
        var rows = await query.OrderBy(x => x.a.DisplayName).Take(500).ToListAsync(ct);
        var jobs = await Db.Bookings.AsNoTracking().Where(b => b.Status == BookingStatus.Completed).GroupBy(b => b.AssessorId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        List = rows.Select(r => (r.a, r.Email, jobs.GetValueOrDefault(r.a.Id))).ToList();
        if (id is { } sid && await Db.Assessors.AsNoTracking().FirstOrDefaultAsync(a => a.Id == sid, ct) is { } sel)
        {
            Selected = sel;
            SelectedEmail = await Db.Accounts.AsNoTracking().Where(a => a.Id == sel.AccountId).Select(a => a.Email).FirstAsync(ct);
        }
    }

    private IActionResult Back(string message, Guid id) => Done(message, null, null, null, new { id });

    public Task<IActionResult> OnPostArrangeAsync(Guid id, DateOnly? until, string? note, CancellationToken ct) => Try(async () =>
    {
        await platform.ArrangeAsync(id, until, note, By, ct);
        return Back(until is null ? "Arranged listing switched off." : $"Listed until {until:d MMMM yyyy}.", id);
    }, new { id });

    public Task<IActionResult> OnPostSuspendAsync(Guid id, string what, string? reason, CancellationToken ct) => Try(async () =>
    {
        var parts = what.Split('-');
        await platform.SuspendAsync(id, parts[0], parts[1] == "on", reason, By, ct);
        return Back(parts[1] == "on" ? $"The {parts[0]} is suspended and the assessor has been told." : $"The {parts[0]} is restored.", id);
    }, new { id });
}
