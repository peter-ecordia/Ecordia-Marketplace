using EcordiaAssess.Core;
using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Pages.Platform;

public sealed class PricesModel(AssessDb db, PlatformService platform, SettingsService settings) : PlatformPage(db)
{
    public List<Price> Prices { get; private set; } = [];
    public FeeSettings Fee { get; private set; } = FeeSettings.Default;
    public TimeLimits Times { get; private set; } = TimeLimits.Default;

    public async Task OnGetAsync(CancellationToken ct)
    {
        Prices = await Db.Prices.AsNoTracking().OrderBy(p => p.Interval).ToListAsync(ct);
        Fee = await settings.FeeAsync(ct);
        Times = await settings.TimesAsync(ct);
    }

    public Task<IActionResult> OnPostPricesAsync(Dictionary<string, string?> prices, CancellationToken ct) => Try(async () =>
    {
        foreach (var (item, text) in prices)
        {
            int? pence = string.IsNullOrWhiteSpace(text) ? null : Money.Parse(text) ?? throw ApiProblem.Invalid($"Enter the {item} price in pounds.");
            await platform.SetPriceAsync(item, pence, By, ct);
        }
        return Done("Prices saved. New purchases pay these from now.");
    });

    public Task<IActionResult> OnPostSettingsAsync(string percent, string minimum, int respondHours, int reviewDays, int fixDays, CancellationToken ct) => Try(async () =>
    {
        if (!decimal.TryParse(percent, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var pc)) throw ApiProblem.Invalid("Enter the fee percentage as a number.");
        var min = Money.Parse(minimum) ?? throw ApiProblem.Invalid("Enter the minimum fee in pounds.");
        await platform.SetFeeAndTimesAsync(pc, min, respondHours, reviewDays, fixDays, By, ct);
        return Done("Saved. New quotes use the new fee; bookings already quoted keep theirs.");
    });
}
