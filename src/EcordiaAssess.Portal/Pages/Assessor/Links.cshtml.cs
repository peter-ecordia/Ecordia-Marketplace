using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Pages.Assessor;

public sealed class LinksModel(AssessDb db, AssessorService assessors) : AssessorPage(db)
{
    public string? Code { get; private set; }
    public List<(AccountLink Link, string Partner, string? Url)> List { get; private set; } = [];

    private async Task LoadListAsync(CancellationToken ct)
    {
        var rows = await Db.AccountLinks.AsNoTracking().Where(l => l.AssessorId == Assessor.Id && l.RemovedUtc == null)
            .Join(Db.Partners.AsNoTracking(), l => l.PartnerId, p => p.Id, (l, p) => new { l, p.Name, p.LaunchUrl }).ToListAsync(ct);
        List = rows.Select(r => (r.l, r.Name, r.LaunchUrl?.Replace("{externalUserId}", Uri.EscapeDataString(r.l.ExternalUserId)))).ToList();
    }

    public Task OnGetAsync(CancellationToken ct) => LoadListAsync(ct);

    public async Task<IActionResult> OnPostCodeAsync(CancellationToken ct)
    {
        Code = await assessors.NewLinkCodeAsync(Assessor, ct);
        await LoadListAsync(ct);
        return Page();
    }

    public Task<IActionResult> OnPostRemoveAsync(Guid linkId, CancellationToken ct) => Try(async () =>
    {
        await assessors.RemoveLinkAsync(Assessor, linkId, ct);
        return Done("Unlinked. The centre account itself isn't affected.");
    });
}
