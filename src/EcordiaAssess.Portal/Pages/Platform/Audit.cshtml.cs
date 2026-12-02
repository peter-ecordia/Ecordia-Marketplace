using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Pages.Platform;

public sealed class AuditModel(AssessDb db) : PlatformPage(db)
{
    public string? Q { get; private set; }
    public List<AuditLog> List { get; private set; } = [];

    public async Task OnGetAsync(string? q, CancellationToken ct)
    {
        Q = q;
        var query = Db.AuditLogs.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(a => a.Actor.Contains(q) || a.Action.Contains(q) || (a.TargetId != null && a.TargetId.Contains(q)));
        List = await query.OrderByDescending(a => a.Id).Take(300).ToListAsync(ct);
    }
}
