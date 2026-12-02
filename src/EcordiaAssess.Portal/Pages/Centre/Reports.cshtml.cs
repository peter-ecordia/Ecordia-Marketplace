using System.Text;
using EcordiaAssess.Core;
using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Pages.Centre;

/// <summary>Spend, turnaround, assessor performance and ratings, exportable for audit (spec 11 "Reporting").</summary>
public sealed class CentreReportsModel(AssessDb db) : CentrePage(db)
{
    public int Spent { get; private set; }
    public int Fees { get; private set; }
    public int Completed { get; private set; }
    public double? AvgTurnaroundDays { get; private set; }
    public double? AvgQuoteHours { get; private set; }
    public int Fixes { get; private set; }
    public List<(Guid Id, string Name, int Jobs, int Spent, double? Days, int Fixes, double? Rating)> ByAssessor { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct)
    {
        var since = DateTime.UtcNow.AddMonths(-12);
        var done = await Db.Bookings.AsNoTracking().Where(b => b.Status == BookingStatus.Completed && b.ClosedUtc >= since).ToListAsync(ct);
        Spent = done.Sum(b => b.CapturedPence ?? 0);
        Fees = done.Sum(b => b.FeeTakenPence ?? 0);
        Completed = done.Count;
        var turn = done.Where(b => b.SubmittedUtc is not null).Select(b => (b.SubmittedUtc!.Value - b.CreatedUtc).TotalDays).ToList();
        AvgTurnaroundDays = turn.Count == 0 ? null : turn.Average();
        var firstQuotes = await Db.Quotes.AsNoTracking().Where(q => q.Version == 1).Join(Db.Bookings.AsNoTracking(), q => q.BookingId, b => b.Id, (q, b) => new { q.CreatedUtc, Requested = b.CreatedUtc }).ToListAsync(ct);
        AvgQuoteHours = firstQuotes.Count == 0 ? null : firstQuotes.Average(x => (x.CreatedUtc - x.Requested).TotalHours);
        var queries = await Db.BookingQueries.AsNoTracking().Select(q => q.AssessorId).ToListAsync(ct);
        Fixes = queries.Count;
        var ratings = await Db.Ratings.AsNoTracking().Where(r => r.From == "centre").ToListAsync(ct);
        var names = await Db.Assessors.AsNoTracking().Where(a => done.Select(b => b.AssessorId).Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.DisplayName, ct);
        ByAssessor = done.GroupBy(b => b.AssessorId).Select(g =>
        {
            var days = g.Where(b => b.SubmittedUtc is not null).Select(b => (b.SubmittedUtc!.Value - b.CreatedUtc).TotalDays).ToList();
            var rs = ratings.Where(r => r.AssessorId == g.Key).Select(r => (double)r.Stars).ToList();
            return (g.Key, names.GetValueOrDefault(g.Key, "Assessor"), g.Count(), g.Sum(b => b.CapturedPence ?? 0), days.Count == 0 ? (double?)null : days.Average(),
                queries.Count(q => q == g.Key), rs.Count == 0 ? (double?)null : rs.Average());
        }).OrderByDescending(x => x.Item4).ToList();
    }

    public async Task<IActionResult> OnGetCsvAsync(CancellationToken ct)
    {
        var rows = await (from b in Db.Bookings.AsNoTracking() join a in Db.Assessors.AsNoTracking() on b.AssessorId equals a.Id orderby b.CreatedUtc select new { b, a.DisplayName }).ToListAsync(ct);
        var results = await Db.BookingResults.AsNoTracking().ToListAsync(ct);
        var sb = new StringBuilder("Reference,Title,Assessor,Asked by,Requested,Approved,Submitted,Closed,Status,Decision,Held,Charged,Booking fee (incl VAT),Learners,Evidence views\r\n");
        var views = await Db.AccessLogs.AsNoTracking().Where(l => l.What == "evidence").GroupBy(l => l.BookingId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        static string D(DateTime? d) => d?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "";
        static string P(int? p) => p is { } x ? (x / 100m).ToString("0.00") : "";
        foreach (var r in rows)
        {
            var b = r.b;
            var decision = results.Where(x => x.BookingId == b.Id).OrderByDescending(x => x.Round).FirstOrDefault()?.Decision;
            sb.Append(string.Join(',', Csv.Cell(b.Reference), Csv.Cell(b.Title), Csv.Cell(r.DisplayName), Csv.Cell(b.RequestedByName), D(b.CreatedUtc), D(b.ApprovedUtc), D(b.SubmittedUtc), D(b.ClosedUtc),
                Csv.Cell(BookingStatus.Label(b.Status)), Csv.Cell(decision is null ? "" : Decisions.Label(decision)), P(b.HoldPence), P(b.CapturedPence), P(b.FeeTakenPence), b.LearnerCount, views.GetValueOrDefault(b.Id))).Append("\r\n");
        }
        return File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(), "text/csv", $"ecordia-assess-bookings-{DateTime.UtcNow:yyyy-MM-dd}.csv");
    }
}
