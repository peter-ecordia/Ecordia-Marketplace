using EcordiaAssess.Core;
using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Pages.Centre;

public sealed class CentreHomeModel(AssessDb db, SettingsService settings, IncentiveService incentives) : CentrePage(db)
{
    public int Action { get; private set; }
    public int Waiting { get; private set; }
    public int Active { get; private set; }
    public int Completed { get; private set; }
    public int Held { get; private set; }
    public int Spent { get; private set; }
    public int Favourites { get; private set; }
    public int RespondHours { get; private set; }
    public int ReviewDays { get; private set; }
    public bool Connected { get; private set; }
    public List<Booking> NeedYou { get; private set; } = [];
    public int FreeLeft { get; private set; }
    public DateTime? FreeUntil { get; private set; }
    /// <summary>Spend (captured) in each of the last 12 months, oldest first, for the dashboard chart.</summary>
    public List<(DateOnly Month, int Pence)> SpendByMonth { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct)
    {
        var counts = await Db.Bookings.AsNoTracking().GroupBy(b => b.Status).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        int N(params string[] s) => s.Sum(x => counts.GetValueOrDefault(x));
        string[] action = [BookingStatus.Quoted, BookingStatus.ChangeRequested, BookingStatus.Submitted];
        Action = N(action);
        Waiting = N(BookingStatus.Requested);
        Active = N(BookingStatus.Approved, BookingStatus.InProgress, BookingStatus.FixRequested, BookingStatus.CancelClaim);
        Completed = N(BookingStatus.Completed);
        Held = await Db.Bookings.AsNoTracking().Where(b => BookingStatus.Held.Contains(b.Status)).SumAsync(b => (int?)b.HoldPence, ct) ?? 0;
        var since = DateTime.UtcNow.AddMonths(-12);
        Favourites = await Db.CentreFavourites.AsNoTracking().CountAsync(f => f.CentreId == Centre.Id, ct);
        Spent = await Db.Bookings.AsNoTracking().Where(b => b.Status == BookingStatus.Completed && b.ClosedUtc >= since).SumAsync(b => (int?)b.CapturedPence, ct) ?? 0;
        var closed = await Db.Bookings.AsNoTracking().Where(b => b.Status == BookingStatus.Completed && b.ClosedUtc >= since).Select(b => new { b.ClosedUtc, b.CapturedPence }).ToListAsync(ct);
        var today = DateOnly.FromDateTime(Uk.Local(DateTime.UtcNow));
        var thisMonth = new DateOnly(today.Year, today.Month, 1);
        SpendByMonth = Enumerable.Range(0, 12).Select(i => thisMonth.AddMonths(i - 11)).Select(m => (m, closed
            .Where(b => b.ClosedUtc is { } c && Uk.Local(c).Year == m.Year && Uk.Local(c).Month == m.Month).Sum(b => b.CapturedPence ?? 0))).ToList();
        NeedYou = await Db.Bookings.AsNoTracking().Where(b => action.Contains(b.Status)).OrderBy(b => b.UpdatedUtc).Take(10).ToListAsync(ct);
        var times = await settings.TimesAsync(ct);
        RespondHours = times.RespondHours;
        ReviewDays = times.ReviewWorkingDays;
        (FreeLeft, _, FreeUntil) = await incentives.FreeBookingsAsync(Centre.Id, null, ct);
        Connected = await Db.CentreConnections.AsNoTracking().AnyAsync(c => c.CentreId == Centre.Id && c.ConnectedUtc != null && c.RevokedUtc == null, ct);
    }
}
