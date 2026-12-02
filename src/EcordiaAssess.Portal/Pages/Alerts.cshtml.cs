using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace EcordiaAssess.Portal.Pages;

/// <summary>Each person's message alerts (section 11.5): email and push each instant, hourly, daily or off; quiet hours; browser push.</summary>
public sealed class AlertsModel(AssessDb db, MessagingService messaging, SettingsService settings, IPushSender push) : PortalPage(db)
{
    public AlertSettings Settings { get; private set; } = null!;
    public string? PushKey => push.PublicKey;
    public int EmailAfter { get; private set; }
    public int EmailGap { get; private set; }

    protected override async Task<IActionResult?> LoadAsync(PageHandlerExecutingContext context)
    {
        if (Session.Mode is not (PortalSession.Centre or PortalSession.Assessor)) return Redirect("/Choose");
        if (Session.Mode == PortalSession.Centre) ViewData["Centre"] = await Db.Centres.FindAsync(Session.CentreId);
        else ViewData["Assessor"] = await Db.Assessors.FindAsync(Session.AssessorId);
        return null;
    }

    public async Task OnGetAsync(CancellationToken ct)
    {
        Settings = await messaging.AlertSettingsAsync(Session.AccountId, ct);
        EmailAfter = await settings.IntAsync(MessagingService.EmailAfterMinutes, 5, ct);
        EmailGap = await settings.IntAsync(MessagingService.EmailGapMinutes, 15, ct);
    }

    public Task<IActionResult> OnPostAsync(string email, string push, string? quietFrom, string? quietUntil, CancellationToken ct) => Try(async () =>
    {
        TimeOnly? Parse(string? s) => string.IsNullOrWhiteSpace(s) ? null : TimeOnly.TryParse(s, out var t) ? t : throw ApiProblem.Invalid("Enter quiet hours as times, for example 21:00.");
        await messaging.SaveAlertSettingsAsync(Session.AccountId, email, push, Parse(quietFrom), Parse(quietUntil), ct);
        return Done("Alerts saved.", Session.Mode == PortalSession.Centre ? "/Centre/Messages" : "/Assessor/Messages", "Open your messages");
    });

    public Task<IActionResult> OnPostPushOffEverywhereAsync(CancellationToken ct) => Try(async () =>
    {
        await messaging.UnsubscribePushAsync(Session.AccountId, null, ct);
        return Done("Push alerts are off on all your browsers.", "/Alerts", "Alerts");
    });
}
