using System.ComponentModel.DataAnnotations;
using EcordiaAssess.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace EcordiaAssess.Portal.Pages;

/// <summary>Everyone signs in with an emailed link. The page says the same either way, so it can't be used to find out who has an account.</summary>
public sealed class SignInModel(AssessDb db, IOptions<SiteOptions> site, Notifier notify, IWebHostEnvironment env) : PageModel
{
    [BindProperty, Required(ErrorMessage = "Enter your email address."), EmailAddress(ErrorMessage = "Enter a valid email address.")]
    public string Email { get; set; } = "";

    public bool Sent { get; private set; }
    public string? Problem { get; private set; }

    /// <summary>Development copies only: the link is shown on screen as well as "emailed" to dev-emails, so nobody has to open a file to sign in.</summary>
    public string? DevLink { get; private set; }
    public bool IsDevelopment => env.IsDevelopment();

    /// <summary>The practice people a development copy is seeded with (README), for one-click sign-in.</summary>
    public static readonly (string Email, string Who)[] PracticePeople =
    [
        ("centre@assess.test", "Sam Patel, centre admin"),
        ("booker@assess.test", "Jo Morgan, centre booker"),
        ("assessor@assess.test", "Alex Rivers, verified assessor"),
        ("new.assessor@assess.test", "Priya Shah, unverified assessor"),
        ("lapsed.assessor@assess.test", "Chris Okafor, expired DBS"),
        ("iqa@assess.test", "Morgan Reid, IQA peer reviewer"),
        ("iqa2@assess.test", "Sasha Lee, IQA peer reviewer"),
        ("platform@assess.test", "Ecordia's platform team"),
    ];

    public void OnGet(bool expired = false, bool ended = false) =>
        Problem = expired ? "That sign-in link has expired or was already used. Ask for a new one." : ended ? "Please sign in again." : null;

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        if (!ModelState.IsValid) return Page();
        var address = Secrets.NormaliseEmail(Email);
        using var _ = DbScope.Use(DbScope.ForPlatform());
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Email == address, ct);
        if (account is null && site.Value.IsPlatformAdmin(address))
        {
            account = new Account { Id = Guid.CreateVersion7(), Email = address, CreatedUtc = DateTime.UtcNow };
            db.Accounts.Add(account);
        }
        if (account is not null)
        {
            var link = await SignInLinks.NewAsync(db, account, site.Value, ct);
            Audit.Add(db, "account", address, "sign_in_link_sent", "account", account.Id.ToString(), ip: HttpContext.Connection.RemoteIpAddress?.ToString());
            await db.SaveChangesAsync(ct);
            await notify.SendAsync(address, "Your Ecordia Assess sign-in link",
                "<p>Here's your link to sign in to Ecordia Assess. It works once, for the next 15 minutes.</p><p>If you didn't ask for this, ignore this email.</p>",
                link, "Sign in to Ecordia Assess", ct);
            if (env.IsDevelopment()) DevLink = link;
        }
        Sent = true;
        return Page();
    }
}

public static class SignInLinks
{
    public static Task<string> NewAsync(AssessDb db, Account account, SiteOptions site, CancellationToken ct, string? then = null)
    {
        var token = Secrets.NewToken();
        db.MagicLinks.Add(new MagicLink { Id = Guid.CreateVersion7(), AccountId = account.Id, TokenHash = Secrets.Hash(token), ExpiresUtc = DateTime.UtcNow.AddMinutes(15), CreatedUtc = DateTime.UtcNow });
        return Task.FromResult($"{site.PortalUrl.TrimEnd('/')}/SignInLink?token={Uri.EscapeDataString(token)}{(then is null ? "" : "&to=" + Uri.EscapeDataString(then))}");
    }
}
