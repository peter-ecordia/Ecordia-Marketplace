using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace EcordiaAssess.Portal.Pages;

public sealed class IndexModel : PageModel
{
    /// <summary>Signed in: straight to where they were working.</summary>
    public IActionResult OnGet() => HttpContext.Portal() is { } s ? Redirect(Places.Home(s.Mode)) : Page();
}
