using System.Net;
using EcordiaAssess.Core;
using EcordiaAssess.Data;
using EcordiaAssess.Data.Payments;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Portal.Infrastructure;

public static class PortalEndpoints
{
    public static void Map(WebApplication app)
    {
        // An assessor's certificate or compliance document: the assessor, any centre user (to check credentials
        // before booking or verifying), or Ecordia's platform team. Opened in the browser, never as a download link to share.
        app.MapGet("/files/credential/{id:guid}", async (Guid id, HttpContext http, AssessDb db) =>
        {
            var s = http.Portal();
            if (s is null) return Results.Redirect("/SignIn");
            using var _ = DbScope.Use(DbScope.ForPlatform());
            var owner = await db.Qualifications.AsNoTracking().Where(q => q.FileId == id).Select(q => (Guid?)q.AssessorId).FirstOrDefaultAsync()
                ?? await db.ComplianceDocuments.AsNoTracking().Where(q => q.FileId == id).Select(q => (Guid?)q.AssessorId).FirstOrDefaultAsync();
            if (owner is null) return Results.NotFound();
            var allowed = s.Mode is PortalSession.Centre or PortalSession.Platform || (s.Mode == PortalSession.Assessor && s.AssessorId == owner);
            if (!allowed) return Results.NotFound();
            var f = await db.Files.AsNoTracking().FirstAsync(x => x.Id == id);
            return Results.File(f.Bytes, f.ContentType, f.FileName, enableRangeProcessing: false);
        });

        // A booking's guidance, standardisation records and receipts: only the booking's two sides (logged).
        app.MapGet("/files/booking/{bookingId:guid}/{documentId:guid}", async (Guid bookingId, Guid documentId, HttpContext http, BookingService bookings, CancellationToken ct) =>
        {
            var s = http.Portal();
            if (s is null || s.Mode is not (PortalSession.Centre or PortalSession.Assessor)) return Results.NotFound();
            try
            {
                var f = await bookings.OpenDocumentAsync(s.Actor, bookingId, documentId, http.Connection.RemoteIpAddress?.ToString(), ct);
                return Results.File(f.Bytes, f.ContentType, f.FileName);
            }
            catch (ApiProblem) { return Results.NotFound(); }
        });

        // Stripe's webhook: subscriptions, holds and payouts read back (also read on return from each Stripe page).
        app.MapPost("/stripe/webhook", async (HttpContext http, IPayments payments, AssessDb db, AssessorService assessors, BookingService bookings, CancellationToken ct) =>
        {
            var body = await new StreamReader(http.Request.Body).ReadToEndAsync(ct);
            var e = payments.ReadWebhook(body, http.Request.Headers["Stripe-Signature"]);
            if (e is null) return Results.BadRequest();
            using var _ = DbScope.Use(DbScope.ForPlatform());
            string? Prop(string name) => e.Object.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;
            var reference = Prop("client_reference_id");
            switch (e.Type)
            {
                case "checkout.session.completed" when reference?.StartsWith(StripeMarks.ReferencePrefix + "sub-") == true:
                    await assessors.ConfirmListingAsync(Prop("id")!, ct);
                    break;
                case "checkout.session.completed" when reference?.StartsWith(StripeMarks.ReferencePrefix + "hold-") == true:
                    await bookings.ConfirmHoldCheckoutAsync(Prop("id")!, ct);
                    break;
                case "customer.subscription.updated" or "customer.subscription.deleted" or "invoice.paid" or "invoice.payment_failed":
                    var subId = e.Type.StartsWith("invoice") ? Prop("subscription") : Prop("id");
                    if (subId is not null && await db.Assessors.FirstOrDefaultAsync(a => a.SubscriptionId == subId, ct) is { } a)
                    {
                        var before = a.Status;
                        await assessors.ReadBackAsync(a, ct);
                        await db.SaveChangesAsync(ct);
                        var notify = http.RequestServices.GetRequiredService<Notifier>();
                        if (e.Type == "invoice.payment_failed")
                            await notify.ToAssessorAccountAsync(a.Id, "Your listing payment didn't go through", "<p>We couldn't take the payment for your listing. Please update your card on Your listing › Card and invoices, or your listing will end.</p>", "/Assessor/Listing", "Your listing", ct);
                        if (before != AssessorStatus.Ended && a.Status == AssessorStatus.Ended)
                            await notify.ToAssessorAccountAsync(a.Id, "Your listing has ended", "<p>Your listing subscription has ended, so you're no longer shown to centres. Bookings you already have carry on.</p>", "/Assessor/Listing", "Your listing", ct);
                    }
                    break;
                case "charge.refunded" or "charge.dispute.created":
                    if (Prop("invoice") is { } refundedInvoice)
                        await http.RequestServices.GetRequiredService<IncentiveService>().PaymentReversedAsync(refundedInvoice, ct);
                    break;
                case "account.updated":
                    if (Prop("id") is { } acct && await db.Assessors.FirstOrDefaultAsync(x => x.ConnectAccountId == acct, ct) is { } who)
                        await assessors.RefreshPayoutsAsync(who, ct);
                    break;
            }
            return Results.Ok();
        }).AllowAnonymous().DisableAntiforgery();

        if (!app.Environment.IsDevelopment()) return;

        // ---- Moving time on for a test (development only): end an assessor's free period now; the jobs then take the
        // first payment (simulated Stripe), which earns their referrer a reward. ----
        app.MapPost("/dev/assess/end-free-period", async (HttpContext http, AssessDb db, IPayments payments, CancellationToken ct) =>
        {
            var email = Secrets.NormaliseEmail((await http.Request.ReadFormAsync(ct))["email"].ToString());
            using var _ = DbScope.Use(DbScope.ForPlatform());
            var a = await (from x in db.Assessors join acc in db.Accounts on x.AccountId equals acc.Id where acc.Email == email select x).FirstOrDefaultAsync(ct);
            if (a?.SubscriptionId is null) return Results.NotFound();
            await payments.SetNextPaymentAsync(a.SubscriptionId, DateTime.UtcNow.AddSeconds(-1), ct);
            a.PaidUntilUtc = a.TrialEndsUtc = DateTime.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { ended = true });
        }).AllowAnonymous().DisableAntiforgery();

        // ---- Practice copies of the national registers' feeds (development only) ----
        app.MapGet("/dev/registers/standards.json", () => Results.Text(PracticeFeeds.StandardsJson(), "application/json")).AllowAnonymous();
        app.MapGet("/dev/registers/lars.zip", () => Results.File(PracticeFeeds.LarsZip(), "application/zip", "lars.zip")).AllowAnonymous();
        app.MapGet("/dev/registers/ofqual.csv", () => Results.Text(PracticeFeeds.OfqualCsv(), "text/csv")).AllowAnonymous();

        // ---- Simulated Stripe, development copies with no Stripe key only ----
        app.MapGet("/dev/stripe/checkout", async (string session, FakePayments fake, CancellationToken ct) =>
        {
            var s = await fake.SessionAsync(session, ct);
            if (s is null) return Results.NotFound();
            var what = s.Mode == "payment" ? $"Hold of {Money.Format(s.AmountPence)} on your card (a hold, not a charge)"
                : s.FreeMonths > 0 ? $"Free for {s.FreeMonths} month{(s.FreeMonths == 1 ? "" : "s")}: nothing taken today" : WebUtility.HtmlEncode(s.Description);
            var cards = s.Mode == "subscription" ? """<fieldset><legend>Test card</legend><label class="check"><input type="radio" name="card" value="new" checked /> <span>A new test card</span></label><label class="check"><input type="radio" name="card" value="repeat" /> <span>The same card as an earlier sign-up (fp_repeat_test)</span></label></fieldset>""" : "";
            return DevPage("Simulated card payment", $"""
                <p class="muted">Simulated Stripe for this development copy: nothing is charged and nothing leaves this computer.</p>
                <div class="panel"><p><strong>{what}</strong></p><p class="muted small">{WebUtility.HtmlEncode(s.Description)}</p>
                <form method="post" action="/dev/stripe/checkout"><input type="hidden" name="session" value="{s.Id}" />{cards}
                <div class="actions"><button class="btn primary" name="decline" value="0" type="submit">Pay with test card</button>
                <button class="btn" name="decline" value="1" type="submit">Go back without paying</button></div></form></div>
                """);
        });
        app.MapPost("/dev/stripe/checkout", async (HttpContext http, FakePayments fake, CancellationToken ct) =>
        {
            var form = await http.Request.ReadFormAsync(ct);
            return Results.Redirect(await fake.CompleteAsync(form["session"]!, form["decline"] == "1", ct, form["card"] == "repeat" ? "fp_repeat_test" : null));
        }).DisableAntiforgery();
        app.MapGet("/dev/stripe/connect", (string account, string @return) => DevPage("Simulated payouts set-up", $"""
            <p class="muted">Simulated Stripe Connect for this development copy.</p>
            <form method="post" action="/dev/stripe/connect" class="panel"><input type="hidden" name="account" value="{WebUtility.HtmlEncode(account)}" /><input type="hidden" name="return" value="{WebUtility.HtmlEncode(@return)}" />
            <p>Bank details: test account ending 0000.</p><button class="btn primary" type="submit">Finish set-up</button></form>
            """));
        app.MapPost("/dev/stripe/connect", async (HttpContext http, FakePayments fake, CancellationToken ct) =>
        {
            var form = await http.Request.ReadFormAsync(ct);
            await fake.SetPayoutsReadyAsync(form["account"]!, ct);
            var back = form["return"].ToString();
            return Results.Redirect(back.StartsWith("http://localhost") || back.StartsWith('/') ? back : "/");
        }).DisableAntiforgery();
        app.MapGet("/dev/stripe/portal", (string @return) => DevPage("Simulated card and invoices", $"""
            <p class="muted">Stripe's card and invoices page, simulated. On a live copy, assessors change their card and download invoices here.</p>
            <p><a class="btn primary" href="{WebUtility.HtmlEncode(@return)}">Back to Ecordia Assess</a></p>
            """));
    }

    private static IResult DevPage(string title, string body) => Results.Content($"""
        <!DOCTYPE html><html lang="en-GB"><head><meta charset="utf-8" /><meta name="viewport" content="width=device-width, initial-scale=1" />
        <title>{title}</title><link rel="stylesheet" href="/portal.css" /></head><body><main id="main" class="page narrow"><h1>{title}</h1>{body}</main></body></html>
        """, "text/html");
}
