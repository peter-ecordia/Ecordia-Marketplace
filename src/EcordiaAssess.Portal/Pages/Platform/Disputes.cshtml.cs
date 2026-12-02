using EcordiaAssess.Core;
using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Pages.Platform;

public sealed class PlatformDisputesModel(AssessDb db) : PlatformPage(db)
{
    public sealed record Row(Dispute Dispute, string Title, string Reference, string Centre, string Assessor, string? Reviewer, int Invites);

    public List<Row> List { get; private set; } = [];
    public int Reviewers { get; private set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        var rows = await (from d in Db.Disputes.AsNoTracking()
                          join b in Db.Bookings.AsNoTracking() on d.BookingId equals b.Id
                          join c in Db.Centres.AsNoTracking() on b.CentreId equals c.Id
                          join a in Db.Assessors.AsNoTracking() on b.AssessorId equals a.Id
                          orderby d.CreatedUtc descending
                          select new { d, b.Title, b.Reference, Centre = c.Name, Assessor = a.DisplayName,
                              Reviewer = Db.Assessors.Where(r => r.Id == d.ReviewerId).Select(r => r.DisplayName).FirstOrDefault(),
                              Invites = Db.DisputeInvites.Count(i => i.DisputeId == d.Id) }).Take(300).ToListAsync(ct);
        List = rows.Select(r => new Row(r.d, r.Title, r.Reference, r.Centre, r.Assessor, r.Reviewer, r.Invites)).ToList();
        Reviewers = await Db.Assessors.CountAsync(a => a.ReviewsDisputes && a.Status == AssessorStatus.Listed && a.VerifiedUtc != null && a.PayoutsReady, ct);
    }
}
