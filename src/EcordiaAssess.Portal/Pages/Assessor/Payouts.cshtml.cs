using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace EcordiaAssess.Portal.Pages.Assessor;

public sealed class PayoutsModel(AssessDb db, AssessorService assessors) : AssessorPage(db)
{
    public bool Refresh { get; private set; }

    public void OnGet(bool refresh) => Refresh = refresh;

    public Task<IActionResult> OnPostSetUpAsync(CancellationToken ct) => Try(async () => Redirect(await assessors.PayoutSetUpUrlAsync(Assessor, Account, ct)));

    public async Task<IActionResult> OnGetBackAsync(CancellationToken ct)
    {
        await assessors.RefreshPayoutsAsync(Assessor, ct);
        return Assessor.PayoutsReady ? Done("Payouts are set up. You can send quotes now.", "/Assessor/Jobs", "See your bookings")
                                     : Failed("Stripe still needs a few details. Carry on setting up payouts.");
    }
}
