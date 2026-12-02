using System.Security.Claims;
using EcordiaAssess.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace EcordiaAssess.Portal.Infrastructure;

/// <summary>
/// Who is using the portal and where they are working. One sign-in can open several places (spec 2, account linking):
/// the freelance portal (if they're an assessor), each centre they belong to, and the Platform pages (Ecordia's team).
/// They switch between them from the header; each place has its own database scope.
/// </summary>
public sealed class PortalSession
{
    public const string AccountClaim = "acc";
    public const string EmailClaim = "email";
    public const string NameClaim = "name";
    public const string ModeClaim = "mode";
    public const string CentreClaim = "cid";
    public const string RoleClaim = "crole";
    public const string AssessorClaim = "aid";

    public const string Assessor = "assessor";
    public const string Centre = "centre";
    public const string Platform = "platform";
    public const string None = "none";

    public Guid AccountId { get; init; }
    public string Email { get; init; } = "";
    public string Name { get; init; } = "";
    public string Mode { get; init; } = None;
    public Guid? CentreId { get; init; }
    public string? CentreRole { get; init; }
    public Guid? AssessorId { get; init; }

    public bool IsCentreAdmin => Mode == Centre && CentreRole == CentreRoles.Admin;

    public Actor Actor => Mode switch
    {
        Centre => new Actor("centre", Name, AccountId, CentreId),
        Assessor => new Actor("assessor", Name, AccountId, null, AssessorId),
        Platform => Data.Actor.Platform(Email),
        _ => new Actor("visitor", Name, AccountId),
    };

    public static PortalSession? From(ClaimsPrincipal p)
    {
        if (p.Identity?.IsAuthenticated != true || !Guid.TryParse(p.FindFirstValue(AccountClaim), out var acc)) return null;
        return new PortalSession
        {
            AccountId = acc,
            Email = p.FindFirstValue(EmailClaim) ?? "",
            Name = p.FindFirstValue(NameClaim) ?? "",
            Mode = p.FindFirstValue(ModeClaim) ?? None,
            CentreId = Guid.TryParse(p.FindFirstValue(CentreClaim), out var c) ? c : null,
            CentreRole = p.FindFirstValue(RoleClaim),
            AssessorId = Guid.TryParse(p.FindFirstValue(AssessorClaim), out var a) ? a : null,
        };
    }

    public static ClaimsPrincipal Principal(Account account, string mode, Guid? centreId = null, string? role = null, Guid? assessorId = null)
    {
        var claims = new List<Claim>
        {
            new(AccountClaim, account.Id.ToString()), new(EmailClaim, account.Email), new(NameClaim, account.FullName),
            new(ClaimTypes.Name, account.Email), new(ModeClaim, mode),
        };
        if (centreId is { } c) claims.Add(new(CentreClaim, c.ToString()));
        if (role is not null) claims.Add(new(RoleClaim, role));
        if (assessorId is { } a) claims.Add(new(AssessorClaim, a.ToString()));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
    }
}

public static class PortalSessionExtensions
{
    public static PortalSession? Portal(this HttpContext http) => http.Items[nameof(PortalSession)] as PortalSession;
}

/// <summary>A place a signed-in person can open.</summary>
public sealed record Place(string Mode, string Label, Guid? CentreId = null, string? Role = null, Guid? AssessorId = null)
{
    public string Key => Mode == PortalSession.Centre ? $"centre:{CentreId}" : Mode;
}

public static class Places
{
    public static async Task<List<Place>> ForAsync(AssessDb db, Account account, SiteOptions site, CancellationToken ct)
    {
        using var _ = DbScope.Use(DbScope.ForPlatform());
        var list = new List<Place>();
        if (await db.Assessors.AsNoTracking().Where(a => a.AccountId == account.Id).Select(a => (Guid?)a.Id).FirstOrDefaultAsync(ct) is { } aid)
            list.Add(new Place(PortalSession.Assessor, "Freelance portal", AssessorId: aid));
        var centres = await (from u in db.CentreUsers.AsNoTracking() join c in db.Centres.AsNoTracking() on u.CentreId equals c.Id
                             where u.AccountId == account.Id && u.Status == "active" orderby c.Name select new { c.Id, c.Name, u.Role }).ToListAsync(ct);
        list.AddRange(centres.Select(c => new Place(PortalSession.Centre, c.Name, c.Id, c.Role)));
        if (site.IsPlatformAdmin(account.Email)) list.Add(new Place(PortalSession.Platform, "Ecordia platform"));
        return list;
    }

    public static string Home(string mode) => mode switch
    {
        PortalSession.Assessor => "/Assessor",
        PortalSession.Centre => "/Centre",
        PortalSession.Platform => "/Platform",
        _ => "/Choose",
    };

    public static async Task OpenAsync(HttpContext http, Account account, Place place) =>
        await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
            PortalSession.Principal(account, place.Mode, place.CentreId, place.Role, place.AssessorId));
}

/// <summary>
/// Checks the session on every request (at least every 30 seconds per person): a centre user is still on that
/// centre's team, an assessor still has their account, a platform admin is still on the list. Then stamps the
/// database scope, so row-level security limits every query to that centre's or that assessor's bookings.
/// </summary>
public sealed class PortalSessionMiddleware(RequestDelegate next, IMemoryCache cache, IOptions<SiteOptions> site)
{
    public async Task InvokeAsync(HttpContext http, AssessDb db)
    {
        var s = PortalSession.From(http.User);
        if (s is null) { await next(http); return; }

        var ok = await cache.GetOrCreateAsync($"portal-ok:{s.AccountId}:{s.Mode}:{s.CentreId}:{s.CentreRole}", async e =>
        {
            e.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(30);
            using var _ = DbScope.Use(DbScope.ForPlatform());
            return s.Mode switch
            {
                PortalSession.Centre => await db.CentreUsers.AsNoTracking().AnyAsync(u => u.AccountId == s.AccountId && u.CentreId == s.CentreId && u.Status == "active" && u.Role == s.CentreRole),
                PortalSession.Assessor => await db.Assessors.AsNoTracking().AnyAsync(a => a.AccountId == s.AccountId && a.Id == s.AssessorId),
                PortalSession.Platform => site.Value.IsPlatformAdmin(s.Email),
                _ => true,
            };
        });
        if (!ok)
        {
            var account = new Account { Id = s.AccountId, Email = s.Email };
            await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, PortalSession.Principal(account, PortalSession.None));
            http.Response.Redirect("/Choose?ended=1");
            return;
        }

        http.Items[nameof(PortalSession)] = s;
        var path = http.Request.Path;
        DbScope? scope = s.Mode switch
        {
            PortalSession.Platform when path.StartsWithSegments("/Platform") => DbScope.ForPlatform(),
            PortalSession.Centre when s.CentreId is { } c => DbScope.ForCentre(c),
            PortalSession.Assessor when s.AssessorId is { } a => DbScope.ForAssessor(a),
            _ => null,
        };
        if (scope is null) { await next(http); return; }
        using (DbScope.Use(scope)) await next(http);
    }
}
