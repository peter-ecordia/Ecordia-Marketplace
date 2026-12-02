using EcordiaAssess.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Infrastructure;

/// <summary>
/// The messages pages for both sides (section 11): the centre's shared inbox and the assessor's marketplace inbox.
/// Loads the header details for the side, and stops centre staff who haven't been given messaging (button help says why).
/// </summary>
public abstract class MessagesPageBase(AssessDb db, MessagingService messaging) : PortalPage(db)
{
    protected MessagingService Messaging { get; } = messaging;
    public bool IsCentre => Session.Mode == PortalSession.Centre;
    public string Base => IsCentre ? "/Centre/Messages" : "/Assessor/Messages";
    public Data.Centre? Centre { get; private set; }
    public Data.Assessor? Assessor { get; private set; }

    protected override async Task<IActionResult?> LoadAsync(PageHandlerExecutingContext context)
    {
        if (IsCentre)
        {
            Centre = await Db.Centres.FirstAsync(c => c.Id == Session.CentreId);
            ViewData["Centre"] = Centre;
            if (!CanMessage)
            {
                TempData["FlashError"] = "Your centre's admin hasn't given you messaging. Ask them to turn it on for you on the Team page.";
                return Redirect("/Centre");
            }
        }
        else
        {
            Assessor = await Db.Assessors.FirstAsync(a => a.Id == Session.AssessorId);
            ViewData["Assessor"] = Assessor;
        }
        return null;
    }
}

/// <summary>One conversation: send (with files), edit within the window, read receipts, mute, report, remove or block, export.</summary>
public abstract class ThreadPageBase(AssessDb db, MessagingService messaging) : MessagesPageBase(db, messaging)
{
    public ThreadView View { get; private set; } = null!;
    [TempData] public string? Prompts { get; set; }
    public string? Draft { get; set; }
    public int AttachmentMb { get; private set; } = 10;
    public int NonCircumventionMonths { get; private set; } = 12;

    public override async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        var settings = HttpContext.RequestServices.GetRequiredService<SettingsService>();
        AttachmentMb = await settings.IntAsync(MessagingService.AttachmentMb, 10);
        NonCircumventionMonths = await settings.IntAsync(MessagingService.NonCircumventionMonths, 12);
        await base.OnPageHandlerExecutionAsync(context, next);
    }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        try
        {
            View = await Messaging.ThreadAsync(Session.Actor, id, ct);
            await Messaging.MarkReadAsync(Session.Actor, id, ct);
        }
        catch (ApiProblem) { return NotFound(); }
        return Page();
    }

    /// <summary>The messages only, for the live update (portal.js swaps them in as they arrive; seen by this person).</summary>
    public async Task<IActionResult> OnGetItemsAsync(Guid id, CancellationToken ct)
    {
        try
        {
            await Messaging.MarkReadAsync(Session.Actor, id, ct);
            View = await Messaging.ThreadAsync(Session.Actor, id, ct);
        }
        catch (ApiProblem) { return NotFound(); }
        return Partial("_ThreadItems", this);
    }

    public async Task<IActionResult> OnGetExportAsync(Guid id, CancellationToken ct)
    {
        try
        {
            var (pdf, name) = await Messaging.ExportAsync(Session.Actor, id, ct);
            return File(pdf, "application/pdf", name);
        }
        catch (ApiProblem) { return NotFound(); }
    }

    public Task<IActionResult> OnPostSendAsync(Guid id, string? body, List<IFormFile>? files, CancellationToken ct) => TryKeep(async () =>
    {
        var uploads = (files ?? []).Select(ToUpload).Where(u => u is not null).Select(u => u!).ToList();
        var r = await Messaging.SendAsync(Session.Actor, id, body, uploads, "web", ct);
        var prompts = new List<string>();
        if (r.LearnerPrompt) prompts.Add("learner");
        if (r.OffPlatformPrompt) prompts.Add("off_platform");
        Prompts = prompts.Count == 0 ? null : string.Join(',', prompts);
        return Redirect($"{Base}/{id}#m-{r.Message.Id}");
    }, async () => { Draft = body; View = await Messaging.ThreadAsync(Session.Actor, id, ct); });

    public Task<IActionResult> OnPostEditAsync(Guid id, Guid messageId, string? body, CancellationToken ct) => Try(async () =>
    {
        await Messaging.EditAsync(Session.Actor, messageId, body, ct);
        Flash = "Message edited. It's marked \"edited\" and the earlier version is kept.";
        return Redirect($"{Base}/{id}#m-{messageId}");
    }, new { id });

    public Task<IActionResult> OnPostMuteAsync(Guid id, bool on, CancellationToken ct) => Try(async () =>
    {
        await Messaging.MuteAsync(Session.Actor, id, on, ct);
        Flash = on ? "Muted: no emails or push alerts for this conversation. Messages still arrive here." : "Unmuted: you'll get alerts for this conversation again.";
        return Redirect($"{Base}/{id}#actions");
    }, new { id });

    public Task<IActionResult> OnPostReportAsync(Guid id, Guid messageId, string reason, string? detail, CancellationToken ct) => Try(async () =>
    {
        await Messaging.ReportAsync(Session.Actor, messageId, reason, detail, ct);
        Flash = "Reported to Ecordia. We act on abuse and illegal content, for example by warning or suspending the account.";
        return Redirect($"{Base}/{id}#m-{messageId}");
    }, new { id });

    /// <summary>The centre removes the assessor, or the assessor blocks the centre (waits while bookings are open).</summary>
    public Task<IActionResult> OnPostBlockAsync(Guid id, CancellationToken ct) => Try(async () =>
    {
        var t = await Messaging.ThreadAsync(Session.Actor, id, ct);
        var row = await Messaging.BlockAsync(Session.Actor, t.Conversation.CentreId, t.Conversation.AssessorId, ct);
        Flash = (IsCentre, row.Status) switch
        {
            (true, "pending") => $"{t.Assessor.DisplayName} will be removed when all your bookings with them close.",
            (true, _) => $"{t.Assessor.DisplayName} is removed: they can't message your centre and won't show in your searches. Both of you keep the conversation.",
            (false, "pending") => $"{t.Centre.Name} will be blocked when all your bookings with them close.",
            _ => $"{t.Centre.Name} is blocked: they can't send you enquiries or requests. Both of you keep the conversation.",
        };
        return Redirect($"{Base}/{id}#actions");
    }, new { id });

    public Task<IActionResult> OnPostLiftAsync(Guid id, CancellationToken ct) => Try(async () =>
    {
        var t = await Messaging.ThreadAsync(Session.Actor, id, ct);
        await Messaging.LiftAsync(Session.Actor, t.Conversation.CentreId, t.Conversation.AssessorId, ct);
        Flash = IsCentre ? $"{t.Assessor.DisplayName} is restored." : $"{t.Centre.Name} is unblocked.";
        return Redirect($"{Base}/{id}#actions");
    }, new { id });

    /// <summary>Why a button isn't showing ("Can't find a button?").</summary>
    public List<string> ButtonHelp()
    {
        var list = new List<string>
        {
            "Edit: only on your own messages, for a few minutes after sending. Messages can't be deleted; every edit is kept.",
            "Report: on the other side's messages, for abuse, threats or illegal content. Ecordia doesn't get involved in disagreements about work, quality or payment.",
        };
        if (View.CannotSend is not null) list.Add("Send: this conversation is read-only. " + View.CannotSend);
        if (View.OpenBookings) list.Add(IsCentre ? "Remove this assessor: while a booking, review window, fix period or peer review is open between you, it waits until they all close." : "Block this centre: while a booking, review window, fix period or peer review is open between you, it waits until they all close.");
        if (!IsCentre) list.Add("Start a conversation: only centres start conversations, with an enquiry or a booking request. You can reply in any conversation a centre has started.");
        if (IsCentre && View.Conversation.Kind == "general") list.Add("Turn into a booking request: shown on your centre's enquiries.");
        return list;
    }
}

/// <summary>An inbox: the newest conversations first, filtered to unread, bookings or general.</summary>
public abstract class InboxPageBase(AssessDb db, MessagingService messaging) : MessagesPageBase(db, messaging)
{
    public List<ConversationSummary> List { get; private set; } = [];
    public string? Show { get; private set; }

    public async Task OnGetAsync(string? show, CancellationToken ct)
    {
        Show = show is "unread" or "bookings" or "general" ? show : null;
        List = await Messaging.InboxAsync(Session.Actor, Show, ct);
    }
}
