using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;

namespace EcordiaAssess.Portal.Pages.Assessor;

/// <summary>What a referrer sees (launch incentives, spec 3.4).</summary>
public sealed class ReferralsModel(AssessDb db, IncentiveService incentives, SettingsService settings) : AssessorPage(db)
{
    public ReferralSummary Summary { get; private set; } = null!;
    public int MonthsReward { get; private set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        Summary = await incentives.SummaryAsync(Assessor, ct);
        MonthsReward = await settings.IntAsync(Assessor.SubscriptionItem == "listing-month" ? SettingsService.ReferralMonthsMonthly : SettingsService.ReferralMonthsYearly, 0, ct);
    }
}
