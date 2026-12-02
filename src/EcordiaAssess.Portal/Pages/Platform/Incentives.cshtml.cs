using EcordiaAssess.Core;
using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Pages.Platform;

/// <summary>Launch incentives (Peter's spec, 2 Dec 2026): every value a setting, changed here.</summary>
public sealed class IncentivesModel(AssessDb db, PlatformService platform, IncentiveService incentives, SettingsService settings) : PlatformPage(db)
{
    public sealed record Row(Referral Referral, string Referrer, string Referred);

    public Dictionary<string, string> Settings { get; private set; } = [];
    public List<Row> Referrals { get; private set; } = [];
    public int InFreePeriod { get; private set; }
    public int FreePeriodsGiven { get; private set; }
    public int FreeBookingsUsed { get; private set; }

    public string S(string key) => Settings.GetValueOrDefault(key, "");

    public async Task OnGetAsync(CancellationToken ct)
    {
        Settings = await settings.AllAsync(ct);
        var now = DateTime.UtcNow;
        InFreePeriod = await Db.Assessors.CountAsync(a => a.TrialEndsUtc > now, ct);
        FreePeriodsGiven = await Db.FreePeriodClaims.CountAsync(ct);
        FreeBookingsUsed = await Db.Quotes.CountAsync(q => q.FeeWaived && q.Status == "approved", ct);
        Referrals = (await (from r in Db.Referrals.AsNoTracking()
                            join a in Db.Assessors.AsNoTracking() on r.ReferrerId equals a.Id
                            join b in Db.Assessors.AsNoTracking() on r.ReferredId equals b.Id
                            orderby r.CreatedUtc descending select new { r, A = a.DisplayName, B = b.DisplayName }).Take(300).ToListAsync(ct))
            .Select(x => new Row(x.r, x.A, x.B)).ToList();
    }

    public Task<IActionResult> OnPostSaveAsync(int freeMonths, int reminderDays, int rewardMonthly, int rewardYearly, int cap, int freeBookings, int freeDays, string? launchDate, CancellationToken ct) => Try(async () =>
    {
        await platform.SetIncentivesAsync(freeMonths, reminderDays, rewardMonthly, rewardYearly, cap, freeBookings, freeDays, launchDate, By, ct);
        return Done("Saved. New sign-ups, referrals and centres get these from now; anyone who already qualified keeps theirs.", "/Platform/Audit?q=setting.changed", "See the changes");
    });

    public Task<IActionResult> OnPostAddAsync(string? referrer, string? referred, CancellationToken ct) => Try(async () =>
    {
        if (string.IsNullOrWhiteSpace(referrer) || string.IsNullOrWhiteSpace(referred)) throw ApiProblem.Invalid("Enter both assessors.");
        await incentives.AddManualReferralAsync(referrer, referred, By, ct);
        return Done("Referral added. If they've already paid, the reward has been worked out.");
    });

    public Task<IActionResult> OnPostWithdrawAsync(Guid id, CancellationToken ct) => Try(async () =>
    {
        var done = await incentives.WithdrawAsync(id, "First payment refunded (withdrawn by Ecordia)", By, ct);
        return done ? Done("Reward withdrawn and the referrer told.") : Failed("Those free months have already started, so the reward can't be withdrawn.");
    });
}
