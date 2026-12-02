using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Pages.Platform;

public sealed class ProblemsModel(AssessDb db, PlatformService platform) : PlatformPage(db)
{
    public List<(ProblemReport Report, string Assessor, string Centre)> List { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct) =>
        List = (await (from r in Db.ProblemReports.AsNoTracking() join a in Db.Assessors.AsNoTracking() on r.AssessorId equals a.Id join c in Db.Centres.AsNoTracking() on r.CentreId equals c.Id
                       orderby r.Status == "open" descending, r.CreatedUtc descending select new { r, a.DisplayName, c.Name }).Take(200).ToListAsync(ct))
            .Select(x => (x.r, x.DisplayName, x.Name)).ToList();

    public Task<IActionResult> OnPostCloseAsync(Guid id, string status, string? outcome, CancellationToken ct) => Try(async () =>
    {
        await platform.CloseProblemAsync(id, status, outcome, By, ct);
        return Done("Saved.");
    });
}
