using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Pages.Assessor;

/// <summary>The listing subscription (spec 2, 7): monthly or yearly, discount codes, VAT shown, renewal care, read-back.</summary>
public sealed class ListingModel(AssessDb db, AssessorService assessors, IncentiveService incentives, SettingsService settings) : AssessorPage(db)
{
    public List<Price> Prices { get; private set; } = [];
    public Price? CurrentPrice { get; private set; }
    public DiscountCode? Code { get; private set; }
    public ListingQuote? Quote { get; private set; }
    public string Item { get; private set; } = "listing-year";
    public string? CodeTyped { get; private set; }
    public bool Cancelled { get; private set; }
    public List<SubscriptionPayment> Payments { get; private set; } = [];
    public FreePeriodOffer Free { get; private set; } = new(0, null);
    public int TrialReminderDays { get; private set; }

    public async Task OnGetAsync(string? item, string? code, bool cancelled, CancellationToken ct)
    {
        Cancelled = cancelled;
        Prices = await Db.Prices.AsNoTracking().OrderBy(p => p.Interval == "year").ToListAsync(ct);
        Item = item ?? Prices.FirstOrDefault(p => p.AmountPence is not null && p.Interval == "year")?.Item ?? Item;
        CodeTyped = code;
        CurrentPrice = Prices.FirstOrDefault(p => p.Item == Assessor.SubscriptionItem);
        if (Assessor.DiscountCodeId is { } dc) Code = await Db.DiscountCodes.AsNoTracking().FirstOrDefaultAsync(d => d.Id == dc, ct);
        if (item is not null && Prices.Any(p => p.Item == item && p.AmountPence is not null))
        {
            try { Quote = await assessors.QuoteListingAsync(item, code, ct); }
            catch (ApiProblem p) { FlashError = p.Detail; }
        }
        Free = await incentives.FreePeriodForAsync(Assessor, Account.Email, ct);
        TrialReminderDays = await settings.IntAsync(SettingsService.FreePeriodReminderDays, 7, ct);
        Payments = await Db.SubscriptionPayments.AsNoTracking().Where(p => p.AssessorId == Assessor.Id).OrderByDescending(p => p.CreatedUtc).ToListAsync(ct);
    }

    public Task<IActionResult> OnPostPayAsync(string item, string? code, CancellationToken ct) => Try(async () =>
        Redirect(await assessors.StartListingAsync(Assessor, Account, item, code, ct)), new { item, code });

    /// <summary>Back from paying: read it back from Stripe straight away (the webhook does the same).</summary>
    public async Task<IActionResult> OnGetPaidAsync(string session, CancellationToken ct)
    {
        using var _ = DbScope.Use(DbScope.ForPlatform());
        var ok = await assessors.ConfirmListingAsync(session, ct);
        return ok ? Done(Assessor.TrialEndsUtc is { } te && te > DateTime.UtcNow
                ? $"You're listed and centres can find you now. Your free period runs until {te.ToLocalTime():d MMMM yyyy}; nothing has been taken."
                : "Paid. You're listed and centres can find you now.", "/Assessor", "See your dashboard")
                  : Failed("We haven't heard from the card payment yet. Refresh this page in a minute.");
    }

    public Task<IActionResult> OnPostRenewAsync(bool renew, CancellationToken ct) => Try(async () =>
    {
        await assessors.SetRenewingAsync(Assessor, renew, ct);
        return Done(renew ? "Your listing will renew as normal." : $"Your listing won't renew. You stay listed until {Assessor.PaidUntilUtc:d MMMM yyyy}.");
    });

    public Task<IActionResult> OnPostCardAsync(CancellationToken ct) => Try(async () => Redirect(await assessors.CardAndInvoicesAsync(Assessor, ct)));
}
