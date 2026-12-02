using EcordiaAssess.Core;
using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Pages.Centre.Bookings;

public sealed class CentreBookingsModel(AssessDb db) : CentrePage(db)
{
    public string Show { get; private set; } = "open";
    public string? Q { get; private set; }
    public List<(Booking Booking, string Assessor)> List { get; private set; } = [];

    public async Task OnGetAsync(string? show, string? q, CancellationToken ct)
    {
        Show = show ?? "open";
        Q = q;
        string[] statuses = Show switch
        {
            "action" => [BookingStatus.Quoted, BookingStatus.ChangeRequested, BookingStatus.Submitted],
            "waiting" => [BookingStatus.Requested],
            "active" => [BookingStatus.Approved, BookingStatus.InProgress, BookingStatus.FixRequested, BookingStatus.CancelClaim],
            "closed" => BookingStatus.Closed,
            "all" => [.. BookingStatus.Open, .. BookingStatus.Closed],
            _ => BookingStatus.Open,
        };
        var query = from b in Db.Bookings.AsNoTracking() join a in Db.Assessors.AsNoTracking() on b.AssessorId equals a.Id where statuses.Contains(b.Status) select new { b, a.DisplayName };
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.b.Title.Contains(q) || x.b.Reference.Contains(q));
        List = (await query.OrderByDescending(x => x.b.UpdatedUtc).Take(300).ToListAsync(ct)).Select(x => (x.b, x.DisplayName)).ToList();
    }
}
