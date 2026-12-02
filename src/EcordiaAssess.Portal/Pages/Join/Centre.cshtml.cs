using EcordiaAssess.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace EcordiaAssess.Portal.Pages.Join;

public sealed class JoinCentreModel(AssessDb db, CentreService centres, Notifier notify, IOptions<SiteOptions> site) : PageModel
{
    public sealed class InputModel
    {
        public string FirstName { get; set; } = "";
        public string LastName { get; set; } = "";
        public string Email { get; set; } = "";
        public string CentreName { get; set; } = "";
        public string Kind { get; set; } = "training_provider";
        public string? Ukprn { get; set; }
        public string? Postcode { get; set; }
        public bool AcceptTerms { get; set; }
    }

    [BindProperty] public InputModel Input { get; set; } = new();
    public bool Sent { get; private set; }
    public string? Problem { get; private set; }

    public void OnGet() { }

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        using var _ = DbScope.Use(DbScope.ForPlatform());
        try
        {
            if (!Input.Email.Contains('@')) throw ApiProblem.Invalid("Enter your work email address.");
            var (account, centre) = await centres.SignUpAsync(new CentreSignUp(Input.Email, Input.FirstName, Input.LastName, Input.CentreName, Input.Kind, Input.Ukprn, Input.Postcode, Input.AcceptTerms), ct);
            var link = await SignInLinks.NewAsync(db, account, site.Value, ct, $"centre:{centre.Id}");
            await db.SaveChangesAsync(ct);
            await notify.SendAsync(account.Email, $"{centre.Name} is on Ecordia Assess",
                "<p>Your centre is signed up. Use this link to sign in and find an assessor. It works once, for the next 15 minutes.</p>", link, "Sign in", ct);
            await notify.ToEcordiaAsync($"New centre on Ecordia Assess: {centre.Name}", $"<p>{EmailHtml.E(centre.Name)} signed up ({EmailHtml.E(account.FullName)}).</p>", "/Platform/Centres", ct);
            Sent = true;
        }
        catch (ApiProblem p) { Problem = p.Detail; db.ChangeTracker.Clear(); }
        return Page();
    }
}
