using System.Text;
using EcordiaAssess.Core;
using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Pages.Assessor;

/// <summary>Earnings, jobs completed, ratings and payouts due (spec 11 "Reporting").</summary>
public sealed class AssessorReportsModel(AssessDb db) : AssessorPage(db)
{
    public int Earned { get; private set; }
    public int Due { get; private set; }
    public int Completed { get; private set; }
    public List<(string Month, int Pence)> ByMonth { get; private set; } = [];
    public List<Invoice> Invoices { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct)
    {
        var since = DateTime.UtcNow.AddMonths(-12);
        Invoices = await Db.Invoices.AsNoTracking().Where(i => i.Kind == "work").OrderByDescending(i => i.IssuedUtc).Take(500).ToListAsync(ct);
        Earned = Invoices.Where(i => i.IssuedUtc >= since).Sum(i => i.TotalPence);
        Completed = await Db.Bookings.AsNoTracking().CountAsync(b => b.Status == BookingStatus.Completed, ct);
        Due = await Db.BookingResults.AsNoTracking().Where(r => Db.Bookings.Any(b => b.Id == r.BookingId && b.Status == BookingStatus.Submitted))
            .GroupBy(r => r.BookingId).Select(g => g.OrderByDescending(r => r.Round).First().ClaimPence).SumAsync(ct);
        ByMonth = Invoices.Where(i => i.IssuedUtc >= since).GroupBy(i => new DateTime(i.IssuedUtc.Year, i.IssuedUtc.Month, 1)).OrderBy(g => g.Key)
            .Select(g => (g.Key.ToString("MMM yyyy"), g.Sum(i => i.TotalPence))).ToList();
    }

    public async Task<IActionResult> OnGetCsvAsync(CancellationToken ct)
    {
        var rows = await Db.Invoices.AsNoTracking().Where(i => i.Kind == "work").OrderBy(i => i.IssuedUtc).ToListAsync(ct);
        var sb = new StringBuilder("Invoice,Date,Centre,Before VAT,VAT,Total\r\n");
        foreach (var i in rows)
            sb.Append(string.Join(',', Csv.Cell(i.Number), Csv.Cell(i.IssuedUtc.ToString("yyyy-MM-dd")), Csv.Cell(i.ToName),
                (i.BeforeVatPence / 100m).ToString("0.00"), (i.VatPence / 100m).ToString("0.00"), (i.TotalPence / 100m).ToString("0.00"))).Append("\r\n");
        return File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(), "text/csv", "ecordia-assess-earnings.csv");
    }
}
