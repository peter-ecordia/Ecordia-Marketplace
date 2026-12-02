using EcordiaAssess.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace EcordiaAssess.Portal.Pages.Join;

/// <summary>Anyone can sign up (spec 2). The emailed link proves the address before anything else happens.</summary>
public sealed class JoinAssessorModel(AssessDb db, AssessorService assessors, Notifier notify, IOptions<SiteOptions> site, SettingsService settings) : PageModel
{
    public sealed class InputModel
    {
        public string FirstName { get; set; } = "";
        public string LastName { get; set; } = "";
        public string Email { get; set; } = "";
        public string? DisplayName { get; set; }
        public string? Mobile { get; set; }
        public string? ReferralCode { get; set; }
        public bool AcceptTerms { get; set; }
        public bool AcceptDpa { get; set; }
    }

    [BindProperty] public InputModel Input { get; set; } = new();
    public bool Sent { get; private set; }
    public string? Problem { get; private set; }
    public int FreeMonths { get; private set; }

    /// <summary>A referral link is /Join/Assessor?ref=CODE (launch incentives, spec 3).</summary>
    public async Task OnGetAsync(string? @ref, CancellationToken ct)
    {
        Input.ReferralCode = @ref;
        FreeMonths = await settings.IntAsync(SettingsService.FreePeriodMonths, 0, ct);
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        using var _ = DbScope.Use(DbScope.ForPlatform());
        try
        {
            if (!Input.Email.Contains('@')) throw ApiProblem.Invalid("Enter your email address.");
            var (account, _) = await assessors.SignUpAsync(new AssessorSignUp(Input.Email, Input.FirstName, Input.LastName, Input.DisplayName ?? "", Input.AcceptTerms, Input.AcceptDpa, Input.Mobile, Input.ReferralCode), ct);
            var link = await SignInLinks.NewAsync(db, account, site.Value, ct, "assessor");
            await db.SaveChangesAsync(ct);
            await notify.SendAsync(account.Email, "Finish signing up to Ecordia Assess",
                "<p>Thanks for signing up as a freelance assessor. Use this link to sign in and set up your profile. It works once, for the next 15 minutes.</p>", link, "Set up my profile", ct);
            Sent = true;
        }
        catch (ApiProblem p) { Problem = p.Detail; db.ChangeTracker.Clear(); }
        FreeMonths = await settings.IntAsync(SettingsService.FreePeriodMonths, 0, ct);
        return Page();
    }
}
