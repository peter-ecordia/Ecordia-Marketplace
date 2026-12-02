using EcordiaAssess.Core;
using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Pages.Assessor;

public sealed class AssessorHomeModel(AssessDb db) : AssessorPage(db)
{
    public List<(bool Done, string Text, string Href)> Todo { get; private set; } = [];
    public int Requests { get; private set; }
    public int Active { get; private set; }
    public int Fixes { get; private set; }
    public int Submitted { get; private set; }
    public int EarnedThisMonth { get; private set; }
    public int ExpiringDocs { get; private set; }
    public List<(DateOnly Month, int Pence)> EarnedByMonth { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct)
    {
        var a = Assessor;
        var counts = await Db.Bookings.AsNoTracking().GroupBy(b => b.Status).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        int N(params string[] s) => s.Sum(x => counts.GetValueOrDefault(x));
        Requests = N(BookingStatus.Requested);
        Active = N(BookingStatus.Approved, BookingStatus.InProgress, BookingStatus.ChangeRequested);
        Fixes = N(BookingStatus.FixRequested, BookingStatus.CancelClaim);
        Submitted = N(BookingStatus.Submitted);
        var monthStart = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        EarnedThisMonth = await Db.Invoices.AsNoTracking().Where(i => i.Kind == "work" && i.IssuedUtc >= monthStart).SumAsync(i => (int?)i.TotalPence, ct) ?? 0;
        var yearAgo = DateTime.UtcNow.AddMonths(-12);
        var paid = await Db.Invoices.AsNoTracking().Where(i => i.Kind == "work" && i.IssuedUtc >= yearAgo).Select(i => new { i.IssuedUtc, i.TotalPence }).ToListAsync(ct);
        EarnedByMonth = MonthChartView.Group(paid.Select(i => ((DateTime?)i.IssuedUtc, i.TotalPence)), DateTime.UtcNow);
        var soon = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30));
        ExpiringDocs = await Db.ComplianceDocuments.AsNoTracking().CountAsync(d => d.AssessorId == a.Id && d.ExpiresOn != null && d.ExpiresOn <= soon, ct);
        var skills = await Db.AssessorSkills.AsNoTracking().CountAsync(s => s.AssessorId == a.Id, ct);
        var quals = await Db.Qualifications.AsNoTracking().CountAsync(q => q.AssessorId == a.Id, ct);
        var docs = await Db.ComplianceDocuments.AsNoTracking().CountAsync(d => d.AssessorId == a.Id, ct);
        var items = new List<(bool, string, string)>
        {
            (a.HourlyPence is not null || a.PerAssessmentPence is not null, "Set your rates and expense rates", "/Assessor/Profile"),
            (skills > 0, "Choose the standards and learning aims you assess", "/Assessor/Skills"),
            (quals > 0, "Add your assessor qualification and certificate", "/Assessor/Credentials"),
            (docs > 0, "Upload insurance, DBS and other compliance documents", "/Assessor/Credentials"),
            (a.InSearch(DateTime.UtcNow) || a.Status == AssessorStatus.Paused, "Pay for your listing", "/Assessor/Listing"),
            (a.PayoutsReady, "Set up payouts so you can be paid", "/Assessor/Payouts"),
        };
        Todo = items.All(i => i.Item1) ? [] : items;
    }
}
