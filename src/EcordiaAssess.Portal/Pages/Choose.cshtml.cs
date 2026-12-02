using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace EcordiaAssess.Portal.Pages;

/// <summary>The account switcher (spec 2): the freelance portal, each centre, the platform, and linked centre accounts.</summary>
public sealed class ChooseModel(AssessDb db, IOptions<SiteOptions> site) : PageModel
{
    public List<Place> List { get; private set; } = [];
    public List<LinkedPlace> Linked { get; private set; } = [];
    public bool Ended { get; private set; }

    private async Task<Account> LoadAsync(CancellationToken ct)
    {
        var s = HttpContext.Portal()!;
        using var _ = DbScope.Use(DbScope.ForPlatform());
        var account = await db.Accounts.FirstAsync(a => a.Id == s.AccountId, ct);
        List = await Places.ForAsync(db, account, site.Value, ct);
        if (List.FirstOrDefault(p => p.Mode == PortalSession.Assessor)?.AssessorId is { } aid)
            Linked = (await db.AccountLinks.AsNoTracking().Where(l => l.AssessorId == aid && l.RemovedUtc == null)
                .Join(db.Partners.AsNoTracking(), l => l.PartnerId, p => p.Id, (l, p) => new { l.Label, l.ExternalUserId, p.LaunchUrl }).ToListAsync(ct))
                .Where(x => x.LaunchUrl != null).Select(x => new LinkedPlace(x.Label, x.LaunchUrl!.Replace("{externalUserId}", Uri.EscapeDataString(x.ExternalUserId)))).ToList();
        return account;
    }

    public async Task OnGetAsync(bool ended, CancellationToken ct)
    {
        Ended = ended;
        ViewData["Session"] = HttpContext.Portal();
        await LoadAsync(ct);
    }

    public async Task<IActionResult> OnPostAsync(string key, CancellationToken ct)
    {
        var account = await LoadAsync(ct);
        var place = List.FirstOrDefault(p => p.Key == key);
        if (place is null) return RedirectToPage();
        await Places.OpenAsync(HttpContext, account, place);
        return Redirect(Places.Home(place.Mode));
    }
}
