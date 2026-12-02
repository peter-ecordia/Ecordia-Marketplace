using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace EcordiaAssess.Portal.Pages;

/// <summary>Uses an emailed (or partner launch) link once. One place: straight there; more: choose.</summary>
public sealed class SignInLinkModel(AssessDb db, IOptions<SiteOptions> site) : PageModel
{
    public string Token { get; private set; } = "";
    public string? To { get; private set; }

    public void OnGet(string token, string? to) { Token = token; To = to; }

    public async Task<IActionResult> OnPostAsync(string token, string? to, CancellationToken ct)
    {
        using var _ = DbScope.Use(DbScope.ForPlatform());
        var hash = Secrets.Hash(token ?? "");
        var link = await db.MagicLinks.FirstOrDefaultAsync(l => l.TokenHash == hash && l.UsedUtc == null && l.ExpiresUtc > DateTime.UtcNow, ct);
        if (link is null) return Redirect("/SignIn?expired=true");
        link.UsedUtc = DateTime.UtcNow;
        var account = await db.Accounts.FirstAsync(a => a.Id == link.AccountId, ct);
        Audit.Add(db, "account", account.Email, "signed_in", "account", account.Id.ToString(), ip: HttpContext.Connection.RemoteIpAddress?.ToString());
        await db.SaveChangesAsync(ct);
        var places = await Places.ForAsync(db, account, site.Value, ct);
        var pick = to is not null ? places.FirstOrDefault(p => p.Key == to) : places.Count == 1 ? places[0] : null;
        if (pick is null)
        {
            await Places.OpenAsync(HttpContext, account, new Place(PortalSession.None, ""));
            return Redirect("/Choose");
        }
        await Places.OpenAsync(HttpContext, account, pick);
        return Redirect(Places.Home(pick.Mode));
    }
}
