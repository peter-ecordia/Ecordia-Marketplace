using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace EcordiaAssess.Portal.Pages.Assessor;

/// <summary>Away status (section 11.9): dates, an automatic reply, and optionally paused in the IQA Pool.</summary>
public sealed class AwayModel(AssessDb db, MessagingService messaging) : AssessorPage(db)
{
    public void OnGet() { }

    public Task<IActionResult> OnPostAsync(DateOnly? from, DateOnly? until, string? message, bool pauseReviews, CancellationToken ct) => Try(async () =>
    {
        if (from is null || until is null) throw ApiProblem.Invalid("Give the first and last day you're away, or choose I'm not away.");
        await messaging.SetAwayAsync(Assessor.Id, from, until, message, pauseReviews, ct);
        return Done($"Away from {from:d MMMM} to {until:d MMMM yyyy}. Centres who message you then get your automatic reply.", "/Assessor/Messages", "Your messages");
    });

    public Task<IActionResult> OnPostClearAsync(CancellationToken ct) => Try(async () =>
    {
        await messaging.SetAwayAsync(Assessor.Id, null, null, null, false, ct);
        return Done("You're no longer shown as away.", "/Assessor/Messages", "Your messages");
    });
}
