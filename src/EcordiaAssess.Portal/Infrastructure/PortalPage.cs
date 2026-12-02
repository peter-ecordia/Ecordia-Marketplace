using EcordiaAssess.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Infrastructure;

/// <summary>Base for signed-in pages: the session, flash messages and turning problems into words on the same page.</summary>
public abstract class PortalPage(AssessDb db) : PageModel
{
    protected AssessDb Db { get; } = db;
    public PortalSession Session { get; private set; } = null!;
    /// <summary>Assessors always; centre staff when an admin, or allowed by an admin (Team page).</summary>
    public bool CanMessage { get; private set; }

    [TempData] public string? Flash { get; set; }
    [TempData] public string? FlashLink { get; set; }
    [TempData] public string? FlashLinkText { get; set; }
    [TempData] public string? FlashError { get; set; }

    public override async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        Session = HttpContext.Portal() ?? throw new InvalidOperationException("No session.");
        ViewData["Session"] = Session;
        // Messaging (section 11): the unread count in the menu, and whether this centre user may message at all.
        if (Session.Mode is PortalSession.Centre or PortalSession.Assessor)
        {
            var messaging = HttpContext.RequestServices.GetRequiredService<MessagingService>();
            CanMessage = Session.Mode == PortalSession.Assessor || await messaging.CentreUserCanMessageAsync(Session.CentreId!.Value, Session.AccountId, HttpContext.RequestAborted);
            ViewData["CanMessage"] = CanMessage;
            if (CanMessage) ViewData["Unread"] = await messaging.UnreadCountAsync(Session.Actor, HttpContext.RequestAborted);
        }
        if (await LoadAsync(context) is { } early) { context.Result = early; return; }
        await next();
    }

    /// <summary>Loads what the page needs before its handler; a result stops it (for example a redirect).</summary>
    protected virtual Task<IActionResult?> LoadAsync(PageHandlerExecutingContext context) => Task.FromResult<IActionResult?>(null);

    protected string? Ip => HttpContext.Connection.RemoteIpAddress?.ToString();

    /// <summary>A green notice that links to what it's about (every green notice links to its item).</summary>
    protected IActionResult Done(string message, string? link = null, string? linkText = null, string? page = null, object? route = null)
    {
        Flash = message;
        FlashLink = link;
        FlashLinkText = linkText;
        return page is null ? RedirectToPage(route) : RedirectToPage(page, route);
    }

    protected IActionResult Failed(string message, object? route = null)
    {
        FlashError = message;
        return RedirectToPage(route);
    }

    /// <summary>Runs an action; an ApiProblem comes back as a red notice on the same page (buttons keep your place).</summary>
    protected async Task<IActionResult> Try(Func<Task<IActionResult>> action, object? route = null)
    {
        try { return await action(); }
        catch (ApiProblem p)
        {
            Db.ChangeTracker.Clear();
            return Failed(p.Detail ?? p.Title, route);
        }
        catch (Data.Payments.PaymentException p)
        {
            Db.ChangeTracker.Clear();
            return Failed($"The payment didn't go through: {p.Message}", route);
        }
    }

    /// <summary>
    /// Like Try, but a problem re-draws the same page with everything the person typed still in it (for long forms:
    /// the profile, a quote, a decision and feedback, a request). <paramref name="reload"/> loads what the page shows.
    /// </summary>
    protected async Task<IActionResult> TryKeep(Func<Task<IActionResult>> action, Func<Task> reload)
    {
        try { return await action(); }
        catch (Exception e) when (e is ApiProblem or Data.Payments.PaymentException)
        {
            Db.ChangeTracker.Clear();
            TempData["FlashError"] = e is ApiProblem p ? p.Detail ?? p.Title : $"The payment didn't go through: {e.Message}";
            await reload();
            return Page();
        }
    }

    protected static Upload? ToUpload(IFormFile? f)
    {
        if (f is null || f.Length == 0) return null;
        if (f.Length > Files.MaxBytes) throw ApiProblem.Invalid("Files can be up to 10 MB.");
        using var ms = new MemoryStream();
        f.CopyTo(ms);
        return new Upload(f.FileName, f.ContentType, ms.ToArray());
    }
}

public abstract class AssessorPage(AssessDb db) : PortalPage(db)
{
    public Assessor Assessor { get; private set; } = null!;
    public Account Account { get; private set; } = null!;

    protected override async Task<IActionResult?> LoadAsync(PageHandlerExecutingContext context)
    {
        Assessor = await Db.Assessors.FirstAsync(a => a.Id == Session.AssessorId);
        Account = await Db.Accounts.FirstAsync(a => a.Id == Session.AccountId);
        ViewData["Assessor"] = Assessor;
        ViewData["Links"] = (await Db.AccountLinks.AsNoTracking().Where(l => l.AssessorId == Assessor.Id && l.RemovedUtc == null)
            .Join(Db.Partners.AsNoTracking(), l => l.PartnerId, p => p.Id, (l, p) => new { l.Label, l.ExternalUserId, p.LaunchUrl }).ToListAsync())
            .Select(x => new LinkedPlace(x.Label, x.LaunchUrl?.Replace("{externalUserId}", Uri.EscapeDataString(x.ExternalUserId)))).ToList();
        return null;
    }
}

public sealed record LinkedPlace(string Label, string? Url);

public abstract class CentrePage(AssessDb db) : PortalPage(db)
{
    public Centre Centre { get; private set; } = null!;
    public bool IsAdmin => Session.IsCentreAdmin;

    protected override async Task<IActionResult?> LoadAsync(PageHandlerExecutingContext context)
    {
        Centre = await Db.Centres.FirstAsync(c => c.Id == Session.CentreId);
        ViewData["Centre"] = Centre;
        return null;
    }

    /// <summary>Admin-only actions (team, connections, paying): a booker sees why the button isn't there.</summary>
    protected IActionResult? AdminOnly() => IsAdmin ? null : Failed("Only your centre's admins can do that.");
}

public abstract class PlatformPage(AssessDb db) : PortalPage(db)
{
    protected string By => Session.Email;
}

/// <summary>One assessor card in search or on the favourites page (Shared/_AssessorCard). Enquiry: show the "Choose for an enquiry" tick box (search, for staff who can message). ReplyMin: replies needed before the reply time shows.</summary>
public sealed record AssessorCardView(AssessorCard Card, bool Favourite, string? Skill = null, bool Bookable = true, string? Note = null, bool Enquiry = false, int ReplyMin = 5);
