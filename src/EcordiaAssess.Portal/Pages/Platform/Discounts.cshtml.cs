using EcordiaAssess.Core;
using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Pages.Platform;

public sealed class DiscountsModel(AssessDb db, PlatformService platform) : PlatformPage(db)
{
    public List<(DiscountCode Code, int Used)> Codes { get; private set; } = [];
    public Dictionary<string, string> PriceNames { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct)
    {
        PriceNames = await Db.Prices.AsNoTracking().ToDictionaryAsync(p => p.Item, p => p.Name, ct);
        var codes = await Db.DiscountCodes.AsNoTracking().OrderByDescending(d => d.CreatedUtc).ToListAsync(ct);
        var uses = await Db.DiscountUses.AsNoTracking().GroupBy(u => u.DiscountCodeId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        Codes = codes.Select(c => (c, uses.GetValueOrDefault(c.Id))).ToList();
    }

    public Task<IActionResult> OnPostCreateAsync(string? code, string? description, string? percent, string? amount, List<string> appliesTo, string duration, int? years,
        DateOnly? endsOn, int? maxUses, CancellationToken ct) => Try(async () =>
    {
        decimal? pc = decimal.TryParse(percent, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var p) ? p : null;
        var d = await platform.CreateDiscountAsync(new DiscountInput(code, description, pc, string.IsNullOrWhiteSpace(amount) ? null : Money.Parse(amount), appliesTo, duration, years, endsOn, maxUses), By, ct);
        return Done($"Code {d.Code} is running: {d.Terms.Describe()}.");
    });

    public Task<IActionResult> OnPostActiveAsync(Guid id, bool active, CancellationToken ct) => Try(async () =>
    {
        await platform.SetDiscountActiveAsync(id, active, By, ct);
        return Done(active ? "Code started again." : "Code stopped. Assessors already using it keep their discount.");
    });
}
