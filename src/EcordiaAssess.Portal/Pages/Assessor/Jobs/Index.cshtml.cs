using EcordiaAssess.Core;
using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Pages.Assessor.Jobs;

public sealed class JobsModel(AssessDb db) : AssessorPage(db)
{
    public string Show { get; private set; } = "open";
    public List<(Booking Booking, string Centre, int? Value)> List { get; private set; } = [];

    public async Task OnGetAsync(string? show, CancellationToken ct)
    {
        Show = show ?? "open";
        string[] statuses = Show switch
        {
            "requests" => [BookingStatus.Requested],
            "active" => [BookingStatus.Approved, BookingStatus.InProgress, BookingStatus.ChangeRequested],
            "fix" => [BookingStatus.FixRequested, BookingStatus.CancelClaim],
            "submitted" => [BookingStatus.Submitted],
            "closed" => BookingStatus.Closed,
            "all" => [.. BookingStatus.Open, .. BookingStatus.Closed],
            _ => BookingStatus.Open,
        };
        var rows = await (from b in Db.Bookings.AsNoTracking()
                          join c in Db.Centres.AsNoTracking() on b.CentreId equals c.Id
                          where statuses.Contains(b.Status)
                          orderby b.UpdatedUtc descending
                          select new { b, c.Name, Value = b.CapturedPence ?? Db.Quotes.Where(q => q.BookingId == b.Id).OrderByDescending(q => q.Version).Select(q => (int?)q.TotalPence).FirstOrDefault() })
                         .Take(200).ToListAsync(ct);
        List = rows.Select(r => (r.b, r.Name, r.Value)).ToList();
    }
}
