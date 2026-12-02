using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace EcordiaAssess.Portal.Pages.Assessor.Reviews;

public sealed class ReviewsModel(AssessDb db, AssessorService assessors, DisputeService disputes, SettingsService settings) : AssessorPage(db)
{
    public List<string> Gaps { get; private set; } = [];
    public int FeePence { get; private set; }
    public List<(DisputeInvite Invite, Dispute Dispute, Booking Booking)> List { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct)
    {
        Gaps = await assessors.ReviewerGapsAsync(Assessor, ct);
        FeePence = await settings.IntAsync(SettingsService.DisputeFee, 2500, ct);
        List = await disputes.MyReviewsAsync(Assessor.Id, ct);
    }

    public Task<IActionResult> OnPostOptInAsync(bool on, CancellationToken ct) => Try(async () =>
    {
        await assessors.SetReviewingAsync(Assessor, on, ct);
        return Done(on ? "Saved: you can be picked at random to review disputes." : "Saved: you won't be picked to review disputes.");
    });
}
