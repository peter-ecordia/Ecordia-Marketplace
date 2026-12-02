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
    public int DisputeFee { get; private set; }
    public int DisputeWindow { get; private set; }
    public int AcceptHours { get; private set; }
    public int DecideDays { get; private set; }
    public Dictionary<string, int> Messaging { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct)
    {
        Prices = await Db.Prices.AsNoTracking().OrderBy(p => p.Interval).ToListAsync(ct);
        Fee = await settings.FeeAsync(ct);
        Times = await settings.TimesAsync(ct);
        DisputeFee = await settings.IntAsync(SettingsService.DisputeFee, 2500, ct);
        DisputeWindow = await settings.IntAsync(SettingsService.DisputeWindowDays, 3, ct);
        AcceptHours = await settings.IntAsync(SettingsService.ReviewerAcceptHours, 48, ct);
        DecideDays = await settings.IntAsync(SettingsService.ReviewerDecideDays, 5, ct);
        foreach (var m in PlatformService.MessagingSettings) Messaging[m.Key] = await settings.IntAsync(m.Key, m.Default, ct);
    }

    public Task<IActionResult> OnPostDisputesAsync(string fee, int windowDays, int acceptHours, int decideDays, CancellationToken ct) => Try(async () =>
    {
        var pence = Money.Parse(fee) ?? throw ApiProblem.Invalid("Enter the review fee in pounds.");
        await platform.SetDisputeSettingsAsync(pence, windowDays, acceptHours, decideDays, By, ct);
        return Done("Saved. New disputes use these; disputes already open keep their fee.");
    });

    public Task<IActionResult> OnPostMessagingAsync(Dictionary<string, int> values, CancellationToken ct) => Try(async () =>
    {
        await platform.SetMessagingSettingsAsync(values, By, ct);
        return Done("Messaging settings saved. They apply from now on.", "/Platform/Prices#messaging", "See the messaging settings");
    });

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
