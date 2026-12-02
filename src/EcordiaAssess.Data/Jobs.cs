using EcordiaAssess.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EcordiaAssess.Data;

public sealed class JobOptions
{
    /// <summary>Run the jobs in this process (the worker does on a server; a development portal does too).</summary>
    public bool Enabled { get; set; } = true;
    public int EverySeconds { get; set; } = 60;
}

/// <summary>
/// Everything time-based (spec 5.6, 6, 11): lapsing unanswered requests, approving charges when the review window
/// closes, refunding when a fix isn't made, closing unclaimed cancellations, renewing card holds before the issuer
/// drops them, delivering webhooks, and reminders for compliance documents and listing renewals. Each step takes a
/// JobLock so only one server does it.
/// </summary>
public sealed class AssessJobs(IServiceScopeFactory scopes, IHttpClientFactory http, ILogger<AssessJobs> log)
{
    public async Task RunOnceAsync(CancellationToken ct)
    {
        using var _ = DbScope.Use(DbScope.ForPlatform());
        await StepAsync("bookings", BookingsAsync, ct);
        await StepAsync("webhooks", async (sp, c) =>
        {
            await Webhooks.DeliverDueAsync(sp.GetRequiredService<AssessDb>(), http.CreateClient("webhooks"), log, c);
        }, ct);
        await StepAsync("reminders", RemindersAsync, ct);
        await StepAsync("registers", (sp, c) => sp.GetRequiredService<RegisterSyncService>().RunDueAsync(c), ct);
        await StepAsync("messages", MessagesAsync, ct);
    }

    private static DateTime _statsRunUtc, _retentionRunUtc;

    /// <summary>
    /// Messaging (section 11): alert emails, push and round-ups; removals and blocks that waited for bookings to close;
    /// average reply times (hourly); deleting conversations past the keeping period (daily).
    /// </summary>
    private static async Task MessagesAsync(IServiceProvider sp, CancellationToken ct)
    {
        var messaging = sp.GetRequiredService<MessagingService>();
        await messaging.ActivateWaitingBlocksAsync(ct);
        await messaging.SendAlertsAsync(ct);
        if (DateTime.UtcNow - _statsRunUtc > TimeSpan.FromHours(1)) { await messaging.RefreshReplyStatsAsync(ct); _statsRunUtc = DateTime.UtcNow; }
        if (DateTime.UtcNow - _retentionRunUtc > TimeSpan.FromHours(24)) { await messaging.ApplyRetentionAsync(ct); _retentionRunUtc = DateTime.UtcNow; }
    }

    /// <summary>For a development copy's "run the jobs now" (tests): reply times straight away.</summary>
    public static void RefreshStatsNextRun() => _statsRunUtc = DateTime.MinValue;

    private async Task StepAsync(string name, Func<IServiceProvider, CancellationToken, Task> step, CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AssessDb>();
            if (!await JobLock.TryTakeAsync(db, "jobs." + name, TimeSpan.FromMinutes(5), ct)) return;
            try { await step(scope.ServiceProvider, ct); }
            finally { await JobLock.ReleaseAsync(db, "jobs." + name, CancellationToken.None); }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogError(e, "Job {Name} failed", name);
        }
    }

    private static async Task BookingsAsync(IServiceProvider sp, CancellationToken ct)
    {
        var db = sp.GetRequiredService<AssessDb>();
        var bookings = sp.GetRequiredService<BookingService>();
        var notify = sp.GetRequiredService<Notifier>();
        var now = DateTime.UtcNow;

        // Requests not answered in time lapse (nothing is held yet, so nothing to release).
        foreach (var b in await db.Bookings.Where(b => b.Status == BookingStatus.Requested && b.RespondByUtc < now).Take(100).ToListAsync(ct))
        {
            b.Status = BookingStatus.Lapsed;
            b.ClosedUtc = now;
            db.BookingEvents.Add(new BookingEvent { BookingId = b.Id, CentreId = b.CentreId, AssessorId = b.AssessorId, Type = "lapsed", Text = "The assessor didn't reply in time, so the request lapsed.", Actor = "Ecordia Assess", CreatedUtc = now });
            Webhooks.Queue(db, b, Webhooks.Lapsed);
            await db.SaveChangesAsync(ct);
            await notify.ToCentreAsync(b, "Request lapsed", "The assessor didn't reply in time, so the request has lapsed. Nothing was charged. You can search for another assessor.", ct);
            await notify.ToAssessorAsync(b, "Request lapsed", "You didn't reply in time, so this request has lapsed.", ct);
        }

        // The review window closed with no query: the charge is approved automatically.
        foreach (var b in await db.Bookings.Where(b => b.Status == BookingStatus.Submitted && b.ReviewEndsUtc < now).Take(50).ToListAsync(ct))
        {
            db.BookingEvents.Add(new BookingEvent { BookingId = b.Id, CentreId = b.CentreId, AssessorId = b.AssessorId, Type = "auto_approved", Text = "The review window closed with no query, so the charge was approved automatically.", Actor = "Ecordia Assess", CreatedUtc = now });
            await bookings.CompleteAsync(b, Actor.System, ct);
        }

        // A fix not made in time: the automatic outcome is a refund (after the dispute window). A cancellation claim
        // not made: the hold goes.
        foreach (var b in await db.Bookings.Where(b => b.Status == BookingStatus.FixRequested && b.FixDueUtc < now).Take(50).ToListAsync(ct))
            await bookings.FixMissedAsync(b, ct);
        // The dispute window closed with nobody sending it to peer review: the automatic outcome goes through.
        foreach (var b in await db.Bookings.Where(b => b.Status == BookingStatus.OutcomePending && b.DisputeWindowEndsUtc < now).Take(50).ToListAsync(ct))
        {
            db.BookingEvents.Add(new BookingEvent { BookingId = b.Id, CentreId = b.CentreId, AssessorId = b.AssessorId, Type = "outcome_applied", Text = "Nobody sent it to peer review in time, so the automatic outcome went through.", Actor = "Ecordia Assess", CreatedUtc = now });
            await bookings.ApplyOutcomeAsync(b, b.PendingOutcome ?? Outcomes.Pay, Actor.System, ct);
        }
        // Peer review: IQAs who don't reply or decide in time are replaced by another picked at random.
        await sp.GetRequiredService<DisputeService>().ChaseReviewersAsync(ct);
        foreach (var b in await db.Bookings.Where(b => b.Status == BookingStatus.CancelClaim && b.FixDueUtc < now).Take(50).ToListAsync(ct))
            await bookings.CloseUnclaimedAsync(b, ct);

        // Card holds last about 7 days at the issuer: renew any 6 days old.
        var renewBefore = now.AddDays(-6);
        foreach (var b in await db.Bookings.Where(b => BookingStatus.Held.Contains(b.Status) && b.HoldPlacedUtc < renewBefore).Take(50).ToListAsync(ct))
            await bookings.RenewHoldAsync(b, ct);
    }

    private static async Task RemindersAsync(IServiceProvider sp, CancellationToken ct)
    {
        var db = sp.GetRequiredService<AssessDb>();
        var notify = sp.GetRequiredService<Notifier>();
        var settings = sp.GetRequiredService<SettingsService>();
        var assessors = sp.GetRequiredService<AssessorService>();
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now);

        // Compliance documents: a reminder before each expiry (spec 11).
        var soon = today.AddDays(await settings.IntAsync(SettingsService.ComplianceDays, 30, ct));
        foreach (var d in await db.ComplianceDocuments.Where(d => d.ExpiresOn != null && d.ExpiresOn <= soon && d.ExpiresOn >= today && (d.ReminderSentFor == null || d.ReminderSentFor != d.ExpiresOn)).Take(100).ToListAsync(ct))
        {
            d.ReminderSentFor = d.ExpiresOn;
            await db.SaveChangesAsync(ct);
            await notify.ToAssessorAccountAsync(d.AssessorId, $"{ComplianceKinds.Label(d.Kind)} expires {d.ExpiresOn:d MMMM}",
                $"<p>Your <strong>{EmailHtml.E(d.Title)}</strong> expires on {d.ExpiresOn:d MMMM yyyy}. Centres see expired documents on your profile before they book, so please upload the new one.</p>",
                "/Assessor/Credentials", "Update your documents", ct);
        }

        // Free periods: a reminder before each ends (launch incentives, spec 2).
        var trialDays = await settings.IntAsync(SettingsService.FreePeriodReminderDays, 7, ct);
        foreach (var a in await db.Assessors.Where(a => a.TrialEndsUtc != null && a.TrialEndsUtc > now && a.TrialEndsUtc <= now.AddDays(trialDays) && a.TrialReminderSentUtc == null && !a.CancelAtPeriodEnd).Take(200).ToListAsync(ct))
        {
            a.TrialReminderSentUtc = now;
            await db.SaveChangesAsync(ct);
            var price = await db.Prices.AsNoTracking().FirstOrDefaultAsync(p => p.Item == a.SubscriptionItem, ct);
            await notify.ToAssessorAccountAsync(a.Id, $"Your free period ends on {a.TrialEndsUtc:d MMMM}",
                $"<p>Your free period on Ecordia Assess ends on {a.TrialEndsUtc:d MMMM yyyy}. Your first payment{(price?.AmountPence is { } p ? $" of {Money.Format(p)} plus VAT" : "")} is taken then, and your listing carries on. To stop it, choose Stop renewing on Your listing before then.</p>",
                "/Assessor/Listing", "Your listing", ct);
        }

        // Listing renewals: read back from Stripe, and a reminder before each renewal.
        var yearDays = await settings.IntAsync(SettingsService.RenewalYearDays, 30, ct);
        var monthDays = await settings.IntAsync(SettingsService.RenewalMonthDays, 3, ct);
        foreach (var a in await db.Assessors.Where(a => a.SubscriptionId != null && a.PaidUntilUtc != null && a.PaidUntilUtc < now.AddDays(yearDays + 1)).Take(200).ToListAsync(ct))
        {
            if (a.PaidUntilUtc < now)
            {
                var before = a.Status;
                await assessors.ReadBackAsync(a, ct);
                await db.SaveChangesAsync(ct);
                if (before != AssessorStatus.Ended && a.Status == AssessorStatus.Ended)
                    await notify.ToAssessorAccountAsync(a.Id, "Your listing has ended", "<p>Your listing subscription has ended, so you're no longer shown to centres. Bookings you already have carry on. You can subscribe again at any time.</p>", "/Assessor/Listing", "Your listing", ct);
                continue;
            }
            var days = a.SubscriptionItem == "listing-month" ? monthDays : yearDays;
            if (a.TrialEndsUtc > now) continue;   // the free period has its own reminder
            if (a.CancelAtPeriodEnd || a.PaidUntilUtc > now.AddDays(days) || a.RenewalReminderForUtc == a.PaidUntilUtc) continue;
            a.RenewalReminderForUtc = a.PaidUntilUtc;
            await db.SaveChangesAsync(ct);
            var price = await db.Prices.AsNoTracking().FirstOrDefaultAsync(p => p.Item == a.SubscriptionItem, ct);
            await notify.ToAssessorAccountAsync(a.Id, $"Your listing renews on {a.PaidUntilUtc:d MMMM}",
                $"<p>Your Ecordia Assess listing renews automatically on {a.PaidUntilUtc:d MMMM yyyy}{(price?.AmountPence is { } p ? $" at {Money.Format(p)} plus VAT" : "")}. To stop it renewing, open Your listing and choose Stop renewing before then.</p>",
                "/Assessor/Listing", "Your listing", ct);
        }

        // Listings Ecordia switched on for someone paying another way end on their date.
        foreach (var a in await db.Assessors.Where(a => a.ArrangedUntil != null && a.ArrangedUntil < today && a.Status == AssessorStatus.Listed && (a.PaidUntilUtc == null || a.PaidUntilUtc < now)).Take(100).ToListAsync(ct))
        {
            a.Status = AssessorStatus.Ended;
            await db.SaveChangesAsync(ct);
        }
    }
}

public sealed class JobsHost(AssessJobs jobs, IOptions<JobOptions> options, ILogger<JobsHost> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!options.Value.Enabled) return;
        log.LogInformation("Ecordia Assess jobs running every {Seconds} s", options.Value.EverySeconds);
        await Task.Delay(TimeSpan.FromSeconds(5), ct);
        while (!ct.IsCancellationRequested)
        {
            await jobs.RunOnceAsync(ct);
            try { await Task.Delay(TimeSpan.FromSeconds(Math.Max(5, options.Value.EverySeconds)), ct); } catch (OperationCanceledException) { }
        }
    }
}
