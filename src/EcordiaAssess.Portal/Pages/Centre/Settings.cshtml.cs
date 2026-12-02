using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Pages.Centre;

public sealed class CentreSettingsModel(AssessDb db, CentreService centres) : CentrePage(db)
{
    public string? Code { get; private set; }
    public List<(CentreConnection Connection, string Partner)> Connections { get; private set; } = [];

    private async Task LoadAsync(CancellationToken ct) =>
        Connections = (await (from c in Db.CentreConnections.AsNoTracking() join p in Db.Partners.AsNoTracking() on c.PartnerId equals p.Id
                              where c.CentreId == Centre.Id && c.ConnectedUtc != null && c.RevokedUtc == null select new { c, p.Name }).ToListAsync(ct))
            .Select(x => (x.c, x.Name)).ToList();

    public Task OnGetAsync(CancellationToken ct) => LoadAsync(ct);

    public async Task<IActionResult> OnPostCodeAsync(CancellationToken ct)
    {
        if (AdminOnly() is { } no) return no;
        Code = await centres.NewConnectionCodeAsync(Centre.Id, Session.Actor, ct);
        await LoadAsync(ct);
        return Page();
    }

    public Task<IActionResult> OnPostRevokeAsync(Guid connectionId, CancellationToken ct) => Try(async () =>
    {
        if (AdminOnly() is { } no) return no;
        await centres.RevokeConnectionAsync(Centre.Id, connectionId, Session.Actor, ct);
        return Done("Disconnected.");
    });

    public async Task<IActionResult> OnPostTermsAsync(bool accept, CancellationToken ct)
    {
        if (AdminOnly() is { } no) return no;
        if (!accept) return Failed("Tick the box to accept the terms.");
        var c = await Db.Centres.FirstAsync(x => x.Id == Centre.Id, ct);
        c.MarketplaceTermsAcceptedUtc = DateTime.UtcNow;
        Audit.Add(Db, "centre", Session.Email, "centre.terms_accepted", "centre", c.Id.ToString());
        await Db.SaveChangesAsync(ct);
        return Done("Terms accepted. You can book assessors now.", "/Centre/Search", "Find an assessor");
    }
}
