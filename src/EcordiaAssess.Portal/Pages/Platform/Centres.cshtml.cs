using EcordiaAssess.Core;
using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Pages.Platform;

public sealed class PlatformCentresModel(AssessDb db) : PlatformPage(db)
{
    public sealed record Row(Data.Centre Centre, int Open, int Done, int Spent, bool Connected, string Admins);

    public List<Row> Centres { get; private set; } = [];
    public List<(Booking Booking, string Centre, string Assessor)> Bookings { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct)
    {
        var since = DateTime.UtcNow.AddMonths(-12);
        var centres = await Db.Centres.AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct);
        var stats = await Db.Bookings.AsNoTracking().GroupBy(b => b.CentreId).Select(g => new
        {
            g.Key,
            Open = g.Count(b => BookingStatus.Open.Contains(b.Status)),
            Done = g.Count(b => b.Status == BookingStatus.Completed),
            Spent = g.Where(b => b.Status == BookingStatus.Completed && b.ClosedUtc >= since).Sum(b => (int?)b.CapturedPence) ?? 0,
        }).ToDictionaryAsync(x => x.Key, ct);
        var connected = await Db.CentreConnections.AsNoTracking().Where(c => c.ConnectedUtc != null && c.RevokedUtc == null).Select(c => c.CentreId).Distinct().ToListAsync(ct);
        var admins = await (from u in Db.CentreUsers.AsNoTracking() join a in Db.Accounts.AsNoTracking() on u.AccountId equals a.Id
                            where u.Role == CentreRoles.Admin && u.Status == "active" select new { u.CentreId, a.Email }).ToListAsync(ct);
        Centres = centres.Select(c => new Row(c, stats.GetValueOrDefault(c.Id)?.Open ?? 0, stats.GetValueOrDefault(c.Id)?.Done ?? 0, stats.GetValueOrDefault(c.Id)?.Spent ?? 0,
            connected.Contains(c.Id), string.Join(", ", admins.Where(a => a.CentreId == c.Id).Select(a => a.Email)))).ToList();
        Bookings = (await (from b in Db.Bookings.AsNoTracking() join c in Db.Centres.AsNoTracking() on b.CentreId equals c.Id join a in Db.Assessors.AsNoTracking() on b.AssessorId equals a.Id
                           orderby b.CreatedUtc descending select new { b, c.Name, a.DisplayName }).Take(100).ToListAsync(ct)).Select(x => (x.b, x.Name, x.DisplayName)).ToList();
    }

    public async Task<IActionResult> OnPostSuspendAsync(Guid id, bool on, CancellationToken ct)
    {
        var c = await Db.Centres.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        c.SuspendedUtc = on ? DateTime.UtcNow : null;
        Audit.Add(Db, "platform", By, on ? "centre.suspended" : "centre.restored", "centre", id.ToString(), c.Name);
        await Db.SaveChangesAsync(ct);
        return Done(on ? $"{c.Name} is suspended: no new bookings." : $"{c.Name} is restored.");
    }
}
