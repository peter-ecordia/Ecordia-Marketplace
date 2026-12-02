using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Pages.Platform;

public sealed class RegistersModel(AssessDb db, PlatformService platform) : PlatformPage(db)
{
    public int Standards, Aims, Retired;

    public async Task OnGetAsync(CancellationToken ct)
    {
        Standards = await Db.Register.CountAsync(r => r.Kind == "standard" && !r.Retired, ct);
        Aims = await Db.Register.CountAsync(r => r.Kind == "aim" && !r.Retired, ct);
        Retired = await Db.Register.CountAsync(r => r.Retired, ct);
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
        var (added, updated, retired) = await platform.ImportRegisterAsync(kind, csv, By, ct);
        return Done($"Imported: {added} added, {updated} updated, {retired} retired.");
    });
}
