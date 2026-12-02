using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace EcordiaAssess.Portal.Pages.Assessor.Reviews;

/// <summary>An IQA's view of a dispute they've been asked to review (spec 11).</summary>
public sealed class ReviewModel(AssessDb db, DisputeService disputes, SettingsService settings, MessagingService messaging) : AssessorPage(db)
{
    public ReviewCase Case { get; private set; } = null!;
    public int DecideDays { get; private set; }
    public string? PostedDecision { get; private set; }
    public string? PostedReasons { get; private set; }
    /// <summary>The booking's messages, names hidden (section 11.7). Read only: the IQA can't message either side.</summary>
    public List<(string Who, DateTime Utc, string Text)> Thread { get; private set; } = [];

    private async Task LoadCaseAsync(Guid id, CancellationToken ct)
    {
        Case = await disputes.CaseAsync(Session.Actor, id, ct);
        DecideDays = await settings.IntAsync(SettingsService.ReviewerDecideDays, 5, ct);
        Thread = await messaging.ThreadForReviewerAsync(Case.Booking.Id, ct);
    }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        try { await LoadCaseAsync(id, ct); }
        catch (ApiProblem) { return NotFound(); }
        return Page();
    }

    private IActionResult Back(string message, Guid id) => Done(message, null, null, null, new { id });

    public Task<IActionResult> OnPostAcceptAsync(Guid id, CancellationToken ct) => Try(async () =>
    {
        await disputes.AcceptAsync(Session.Actor, id, ct);
        return Back("Accepted. The evidence, the work and both sides' statements are below.", id);
    }, new { id });

    public Task<IActionResult> OnPostDeclineAsync(Guid id, string? reason, CancellationToken ct) => Try(async () =>
    {
        await disputes.DeclineAsync(Session.Actor, id, reason, ct);
        return Done("Thanks for letting us know. Another IQA is being picked.", "/Assessor/Reviews", "Your reviews", "/Assessor/Reviews/Index");
    }, new { id });

    public Task<IActionResult> OnPostDecideAsync(Guid id, string? decision, string? reasons, CancellationToken ct)
    {
        (PostedDecision, PostedReasons) = (decision, reasons);
        return TryKeep(async () =>
        {
            await disputes.DecideAsync(Session.Actor, id, decision, reasons, ct);
            return Back("Decision sent to both sides. Thank you.", id);
        }, () => LoadCaseAsync(id, ct));
    }

    /// <summary>Links, not forms: the evidence and documents open elsewhere (Content-Security-Policy form-action).</summary>
    public Task<IActionResult> OnGetEvidenceAsync(Guid id, Guid evidenceId, CancellationToken ct) => Try(async () =>
    {
        var url = await disputes.OpenEvidenceAsync(Session.Actor, id, evidenceId, Ip, ct);
        return url is null ? Failed("This evidence has no link.", new { id }) : Redirect(url);
    }, new { id });

    public Task<IActionResult> OnGetDocumentAsync(Guid id, Guid documentId, CancellationToken ct) => Try(async () =>
    {
        var f = await disputes.OpenDocumentAsync(Session.Actor, id, documentId, Ip, ct);
        return File(f.Bytes, f.ContentType, f.FileName);
    }, new { id });
}
