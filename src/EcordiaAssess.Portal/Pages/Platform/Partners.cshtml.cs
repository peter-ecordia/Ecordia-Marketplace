using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace EcordiaAssess.Portal.Pages.Platform;

public sealed class PartnersModel(AssessDb db, PlatformService platform, IOptions<SiteOptions> site) : PlatformPage(db)
{
    public sealed record Row(Partner Partner, List<ApiKey> Keys, int Centres, int Pending, string? LastError);

    public List<Row> Partners { get; private set; } = [];
    public string? NewKey { get; private set; }
    public string? NewKeyFor { get; private set; }
    public string ApiUrl => site.Value.ApiUrl.TrimEnd('/');

    private async Task LoadAsync(CancellationToken ct)
    {
        var partners = await Db.Partners.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct);
        var keys = await Db.ApiKeys.AsNoTracking().OrderByDescending(k => k.CreatedUtc).ToListAsync(ct);
        var centres = await Db.CentreConnections.AsNoTracking().Where(c => c.ConnectedUtc != null && c.RevokedUtc == null && c.PartnerId != null).GroupBy(c => c.PartnerId!.Value).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var pending = await Db.WebhookDeliveries.AsNoTracking().Where(d => d.DeliveredUtc == null).GroupBy(d => d.PartnerId).Select(g => new { g.Key, N = g.Count(), Err = g.OrderByDescending(d => d.CreatedUtc).Select(d => d.LastError).FirstOrDefault() }).ToDictionaryAsync(x => x.Key, ct);
        Partners = partners.Select(p => new Row(p, keys.Where(k => k.PartnerId == p.Id).ToList(), centres.GetValueOrDefault(p.Id), pending.GetValueOrDefault(p.Id)?.N ?? 0, pending.GetValueOrDefault(p.Id)?.Err)).ToList();
    }

    public Task OnGetAsync(CancellationToken ct)
    {
        // Shown once, on the page after the one that made it, so refreshing doesn't make another key.
        NewKey = TempData["NewKey"] as string;
        NewKeyFor = TempData["NewKeyFor"] as string;
        return LoadAsync(ct);
    }

    public Task<IActionResult> OnPostAddAsync(string name, string? webhookUrl, string? launchUrl, CancellationToken ct) => Try(async () =>
    {
        var p = await platform.AddPartnerAsync(name, webhookUrl, launchUrl, By, ct);
        return Done($"{p.Name} added. Record its signed data processing agreement, then make its API key.");
    });

    public Task<IActionResult> OnPostUpdateAsync(Guid id, string? webhookUrl, string? launchUrl, bool dpa, CancellationToken ct) => Try(async () =>
    {
        await platform.UpdatePartnerAsync(id, webhookUrl, launchUrl, dpa, By, ct);
        return Done("Saved.");
    });

    public async Task<IActionResult> OnPostKeyAsync(Guid id, string? name, CancellationToken ct)
    {
        try
        {
            TempData["NewKey"] = await platform.NewApiKeyAsync(id, name ?? "", By, ct);
            TempData["NewKeyFor"] = await Db.Partners.AsNoTracking().Where(p => p.Id == id).Select(p => p.Name).FirstAsync(ct);
        }
        catch (ApiProblem p) { FlashError = p.Detail; }
        return RedirectToPage();
    }

    public Task<IActionResult> OnPostRevokeAsync(Guid keyId, CancellationToken ct) => Try(async () =>
    {
        await platform.RevokeApiKeyAsync(keyId, By, ct);
        return Done("Key revoked.");
    });
}
