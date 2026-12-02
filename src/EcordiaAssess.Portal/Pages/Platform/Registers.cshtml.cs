using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace EcordiaAssess.Portal.Pages.Platform;

public sealed class RegistersModel(AssessDb db, PlatformService platform, RegisterSyncService sync, IOptions<RegisterFeedOptions> feeds) : PlatformPage(db)
{
    public int Standards, Aims, Retired;
    public List<RegisterSync> Runs { get; private set; } = [];
    public bool Enabled => feeds.Value.Enabled;
    public string? StandardsUrl => NullIfEmpty(feeds.Value.Standards.Url);
    public string? LarsUrl => NullIfEmpty(feeds.Value.Lars.Url);
    public string? OfqualUrl => NullIfEmpty(feeds.Value.Ofqual.Url);
    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    public Task<IActionResult> OnPostRunAsync(string kind, CancellationToken ct) => Try(async () =>
    {
        if ((kind == "standard" ? StandardsUrl : LarsUrl) is null) throw ApiProblem.Conflict("That feed's address isn't set on this copy.");
        var r = await sync.RunAsync(kind, By, ct);
        return r.Status == "ok" ? Done($"Updated: {r.Added} added, {r.Changed} changed, {r.Withdrawn} withdrawn (still choosable).") : Failed($"The update failed: {r.Error} The last good copy is still in use.");
    });

    public async Task OnGetAsync(CancellationToken ct)
    {
        Standards = await Db.Register.CountAsync(r => r.Kind == "standard" && !r.Retired, ct);
        Aims = await Db.Register.CountAsync(r => r.Kind == "aim" && !r.Retired, ct);
        Retired = await Db.Register.CountAsync(r => r.Retired, ct);
        Runs = await Db.RegisterSyncs.AsNoTracking().OrderByDescending(r => r.StartedUtc).Take(30).ToListAsync(ct);
    }

    public Task<IActionResult> OnPostAsync(string kind, IFormFile? file, string? text, CancellationToken ct) => Try(async () =>
    {
        var csv = text ?? "";
        if (file is { Length: > 0 })
        {
            if (file.Length > 20 * 1024 * 1024) throw ApiProblem.Invalid("The file is over 20 MB.");
            using var reader = new StreamReader(file.OpenReadStream());
            csv = await reader.ReadToEndAsync(ct);
        }
        var (added, updated) = await platform.ImportRegisterAsync(kind, csv, By, ct);
        return Done($"Imported: {added} added, {updated} updated. Nothing is withdrawn by a by-hand import.");
    });
}
