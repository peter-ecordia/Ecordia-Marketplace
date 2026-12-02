using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Pages.Platform;

/// <summary>Ecordia's moderation queue for reported messages (section 11.6).</summary>
public sealed class MessageReportsModel(AssessDb db, MessagingService messaging) : PlatformPage(db)
{
    public List<ReportView> List { get; private set; } = [];
    public bool Closed { get; private set; }
    public int OpenCount { get; private set; }

    public async Task OnGetAsync(bool closed, CancellationToken ct)
    {
        Closed = closed;
        List = await messaging.ReportsAsync(!closed, ct);
        OpenCount = await Db.MessageReports.CountAsync(r => r.Status == "open", ct);
    }

    public Task<IActionResult> OnPostHandleAsync(Guid id, string outcome, string? note, CancellationToken ct) => Try(async () =>
    {
        await messaging.HandleReportAsync(id, outcome, note, By, ct);
        return Done("Saved. The report is dealt with.", $"/Platform/MessageReports?closed=true#r-{id}", "See it");
    });
}
