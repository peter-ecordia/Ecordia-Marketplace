using EcordiaAssess.Core;
using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Pages.Platform;

public sealed class PlatformHomeModel(AssessDb db) : PlatformPage(db)
{
    public List<(DateOnly Month, int Pence)> FeesByMonth = [];
    public int Listed, Unpaid, Verified, Centres, OpenBookings, Held, Fees, Problems, FailedWebhooks;
    public bool PricesMissing;

    public async Task OnGetAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now);
        Listed = await Db.Assessors.CountAsync(a => a.Status == AssessorStatus.Listed && ((a.PaidUntilUtc != null && a.PaidUntilUtc > now) || (a.ArrangedUntil != null && a.ArrangedUntil >= today)), ct);
        Unpaid = await Db.Assessors.CountAsync(a => a.Status == AssessorStatus.Unpaid, ct);
        Verified = await Db.Assessors.CountAsync(a => a.VerifiedUtc != null, ct);
        Centres = await Db.Centres.CountAsync(ct);
        OpenBookings = await Db.Bookings.CountAsync(b => BookingStatus.Open.Contains(b.Status), ct);
        Held = await Db.Bookings.Where(b => BookingStatus.Held.Contains(b.Status)).SumAsync(b => (int?)b.HoldPence, ct) ?? 0;
        var since = now.AddMonths(-12);
        Fees = await Db.Bookings.Where(b => b.Status == BookingStatus.Completed && b.ClosedUtc >= since).SumAsync(b => (int?)b.FeeTakenPence, ct) ?? 0;
        var fees = await Db.Bookings.Where(b => b.Status == BookingStatus.Completed && b.ClosedUtc >= since).Select(b => new { b.ClosedUtc, b.FeeTakenPence }).ToListAsync(ct);
        FeesByMonth = MonthChartView.Group(fees.Select(b => (b.ClosedUtc, (int)(b.FeeTakenPence ?? 0))), DateTime.UtcNow);
        Problems = await Db.ProblemReports.CountAsync(p => p.Status == "open", ct);
        FailedWebhooks = await Db.WebhookDeliveries.CountAsync(d => d.DeliveredUtc == null && d.Attempts >= 3, ct);
        PricesMissing = await Db.Prices.AllAsync(p => p.AmountPence == null, ct);
    }
}
