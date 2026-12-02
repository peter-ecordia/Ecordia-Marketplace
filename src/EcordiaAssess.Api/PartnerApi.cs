using EcordiaAssess.Core;
using EcordiaAssess.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EcordiaAssess.Api;

/// <summary>
/// The public partner API (spec 10 "API areas"): Search, Bookings, Results, and account linking. Webhooks go the
/// other way (Data/Webhooks.cs). Learner evidence is never sent here: only ids, titles and the partner's own links.
/// </summary>
public static partial class PartnerApi
{
    public sealed record ConnectRequest(string Code, string ExternalCentreId);
    public sealed record EvidenceItem(string Title, string? ExternalId, string? LearnerRef, string? ViewUrl);
    public sealed record Person(string Name, string? Email);
    public sealed record CreateBooking(Guid AssessorId, string Title, string? Details, string? Standard, string? Aim, string Mode, string? Location,
        DateOnly? WantedBy, int? LearnerCount, bool AllowAdding, List<string>? AddTypes, List<EvidenceItem>? Evidence, string? ExternalRef, Person? RequestedBy);
    public sealed record ApproveRequest(string PayerEmail);
    public sealed record ReasonRequest(string? Reason);
    public sealed record QueryRequest(string Ground, string Detail);
    public sealed record RatingRequest(int Stars, string? Comment);
    public sealed record StatementRequest(string? Statement);
    public sealed record LinkRequest(string Code, string ExternalUserId, string? Label);

    /// <summary>The partner calling (from its API key) and, for centre calls, the centre it's acting for.</summary>
    private sealed record Caller(Partner Partner, Guid? CentreId)
    {
        public Actor Actor(string? name = null) => new("partner", name ?? Partner.Name, null, CentreId, null, Partner.Id);
    }

    public static void Map(WebApplication app)
    {
        var v1 = app.MapGroup("/v1").WithTags("Ecordia Assess");

        // ---- Search ----
        v1.MapGet("/assessors", async (string? standard, string? aim, string? q, string? mode, bool? verified, int? maxHourlyPence, bool? favourites, int? replyWithinHours, HttpContext http, CentreService centres, CancellationToken ct) =>
        {
            // With the Ecordia-Centre header each assessor says whether they're one of that centre's favourites;
            // favourites=true (which needs the header) lists only those.
            var forCentre = favourites == true || !string.IsNullOrEmpty(http.Request.Headers["Ecordia-Centre"].ToString());
            var caller = await AuthAsync(http, ct, centre: forCentre);
            using var _ = caller.CentreId is { } c ? DbScope.Use(DbScope.ForCentre(c)) : null;
            var kind = standard is not null ? "standard" : aim is not null ? "aim" : null;
            var cards = await centres.SearchAsync(new SearchFilter(kind, standard ?? aim, q, mode, verified == true, maxHourlyPence, "rating", favourites == true ? caller.CentreId : null, caller.CentreId, replyWithinHours), ct, 100);
            var favs = caller.CentreId is { } id ? await centres.FavouriteIdsAsync(id, ct) : null;
            var replyMin = await http.RequestServices.GetRequiredService<SettingsService>().IntAsync(MessagingService.ReplyMin, 5, ct);
            return Results.Ok(cards.Select(x => AssessorJson(x, favs?.Contains(x.Assessor.Id), replyMin)));
        }).WithSummary("Find assessors by apprenticeship standard or learning aim, with rates, expense rates, availability, verification and ratings. Send Ecordia-Centre to mark the centre's favourites; favourites=true lists only those. replyWithinHours keeps assessors who usually reply within that many working hours; with the header, assessors the centre removed or who blocked it are left out.");

        // ---- Favourites (the centre's own list, shared by its team; the assessor isn't told) ----
        v1.MapGet("/centre/favourites", async (HttpContext http, CentreService centres, CancellationToken ct) =>
        {
            var caller = await AuthAsync(http, ct);
            using var _ = DbScope.Use(DbScope.ForCentre(caller.CentreId!.Value));
            var list = await centres.FavouritesAsync(caller.CentreId.Value, ct);
            return Results.Ok(list.Select(f => new { assessor = AssessorJson(f.Card, true), bookable = f.Bookable, added_by = f.AddedBy, added = f.AddedUtc }));
        }).WithSummary("The centre's favourite assessors, newest first. Favourites not taking bookings at the moment stay on the list with bookable false.");

        v1.MapPut("/centre/favourites/{assessorId:guid}", async (Guid assessorId, string? by, HttpContext http, CentreService centres, CancellationToken ct) =>
        {
            var caller = await AuthAsync(http, ct);
            using var _ = DbScope.Use(DbScope.ForCentre(caller.CentreId!.Value));
            await centres.AddFavouriteAsync(caller.CentreId.Value, assessorId, caller.Actor(by), ct);
            return Results.NoContent();
        }).WithSummary("Add an assessor to the centre's favourites (doing it twice is fine). 'by' names the person, for the audit trail.");

        v1.MapDelete("/centre/favourites/{assessorId:guid}", async (Guid assessorId, string? by, HttpContext http, CentreService centres, CancellationToken ct) =>
        {
            var caller = await AuthAsync(http, ct);
            using var _ = DbScope.Use(DbScope.ForCentre(caller.CentreId!.Value));
            await centres.RemoveFavouriteAsync(caller.CentreId.Value, assessorId, caller.Actor(by), ct);
            return Results.NoContent();
        }).WithSummary("Take an assessor off the centre's favourites (doing it twice is fine).");

        v1.MapGet("/assessors/{id:guid}", async (Guid id, HttpContext http, CentreService centres, AssessDb db, CancellationToken ct) =>
        {
            await AuthAsync(http, ct, centre: false);
            var a = await db.Assessors.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.Status != AssessorStatus.Unpaid, ct) ?? throw ApiProblem.NotFound("That assessor");
            var card = (await centres.CardsAsync([a], ct))[0];
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var docs = await db.ComplianceDocuments.AsNoTracking().Where(d => d.AssessorId == id).Select(d => new { d.Kind, d.Title, expires_on = d.ExpiresOn, expired = d.ExpiresOn != null && d.ExpiresOn < today }).ToListAsync(ct);
            var quals = await db.Qualifications.AsNoTracking().Where(q => q.AssessorId == id).Select(q => new { q.Kind, q.Title, awarded_on = q.AwardedOn }).ToListAsync(ct);
            return Results.Ok(new { assessor = AssessorJson(card), bio = a.Bio, qualifications = quals, compliance = docs, bookable = a.InSearch(DateTime.UtcNow) });
        }).WithSummary("One assessor's profile. Contact details are never sent: they're shared in the booking.confirmed webhook.");

        // ---- Centre connection (each centre authorises its own) ----
        v1.MapPost("/centres/connect", async (ConnectRequest body, HttpContext http, PartnerService partners, CancellationToken ct) =>
        {
            var caller = await AuthAsync(http, ct, centre: false);
            var centre = await partners.ConnectCentreAsync(caller.Partner, body.Code, body.ExternalCentreId, ct);
            return Results.Ok(new { centre_id = centre.Id, name = centre.Name, external_centre_id = body.ExternalCentreId });
        }).WithSummary("Connect a centre: its admin made a one-off code in Ecordia Assess (Centre settings › Connections).");

        v1.MapGet("/centre", async (HttpContext http, IncentiveService incentives, AssessDb db, CancellationToken ct) =>
        {
            var caller = await AuthAsync(http, ct);
            var (left, offered, until) = await incentives.FreeBookingsAsync(caller.CentreId!.Value, null, ct);
            using var _ = DbScope.Use(DbScope.ForPlatform());
            var c = await db.Centres.AsNoTracking().FirstAsync(x => x.Id == caller.CentreId, ct);
            return Results.Ok(new { id = c.Id, name = c.Name, free_bookings = new { left, offered, until } });
        }).WithSummary("The connected centre, and its free bookings: no booking fee on its first jobs within the offer's time limit.");

        // ---- Bookings ----
        v1.MapPost("/bookings", async (CreateBooking body, HttpContext http, BookingService bookings, CancellationToken ct) =>
        {
            var caller = await AuthAsync(http, ct);
            using var _ = DbScope.Use(DbScope.ForCentre(caller.CentreId!.Value));
            var (kind, code) = body.Standard is not null ? ("standard", body.Standard) : body.Aim is not null ? ("aim", body.Aim) : ((string?)null, (string?)null);
            var name = body.RequestedBy?.Name is { Length: > 0 } n ? $"{n} (via {caller.Partner.Name})" : caller.Partner.Name;
            var b = await bookings.RequestAsync(caller.Actor(name), caller.CentreId.Value, new BookingRequest(body.AssessorId, body.Title, body.Details, kind, code,
                body.Mode, body.Location, body.WantedBy, body.LearnerCount ?? 1, body.AllowAdding, body.AddTypes ?? [],
                (body.Evidence ?? []).Select(e => new EvidenceInput(e.Title, e.ExternalId, e.LearnerRef, e.ViewUrl)).ToList(), body.ExternalRef, name), ct);
            return Results.Created($"/v1/bookings/{b.Id}", await BookingJsonAsync(b.Id, http, ct));
        }).WithSummary("Send a request for a quote, with the learner evidence chosen (ids, titles and your view links only).");

        v1.MapGet("/bookings", async (string? status, HttpContext http, AssessDb db, CancellationToken ct) =>
        {
            var caller = await AuthAsync(http, ct);
            using var _ = DbScope.Use(DbScope.ForCentre(caller.CentreId!.Value));
            var q = db.Bookings.AsNoTracking().Where(b => b.CentreId == caller.CentreId);
            if (status is not null) q = q.Where(b => b.Status == status);
            var list = await q.OrderByDescending(b => b.UpdatedUtc).Take(200).Select(b => new { b.Id, b.Reference, external_ref = b.ExternalRef, b.Status, b.Title, assessor_id = b.AssessorId, updated = b.UpdatedUtc }).ToListAsync(ct);
            return Results.Ok(list);
        }).WithSummary("The centre's bookings, newest change first.");

        v1.MapGet("/bookings/{id:guid}", async (Guid id, HttpContext http, CancellationToken ct) =>
        {
            var caller = await AuthAsync(http, ct);
            using var _ = DbScope.Use(DbScope.ForCentre(caller.CentreId!.Value));
            return Results.Ok(await BookingJsonAsync(id, http, ct));
        }).WithSummary("A booking: status, quotes (each fee and expense on its own line, VAT, booking fee, hold), times and money.");

        v1.MapPost("/bookings/{id:guid}/quote/approve", async (Guid id, ApproveRequest body, HttpContext http, BookingService bookings, CancellationToken ct) =>
        {
            var caller = await AuthAsync(http, ct);
            using var _ = DbScope.Use(DbScope.ForCentre(caller.CentreId!.Value));
            var r = await bookings.ApproveQuoteAsync(caller.Actor(), id, body.PayerEmail, ct);
            return Results.Ok(new { done = r.Done, checkout_url = r.CheckoutUrl, message = r.Message });
        }).WithSummary("Approve the quote (or a quote change). With a card saved the hold is placed at once; otherwise send the centre user to checkout_url to pay by card.");

        v1.MapPost("/bookings/{id:guid}/quote-change/refuse", async (Guid id, ReasonRequest body, HttpContext http, BookingService bookings, CancellationToken ct) =>
            await CentreAction(http, ct, (c, a) => bookings.RefuseChangeAsync(a, id, body.Reason, ct)));
        v1.MapPost("/bookings/{id:guid}/withdraw", async (Guid id, HttpContext http, BookingService bookings, CancellationToken ct) =>
            await CentreAction(http, ct, (c, a) => bookings.WithdrawAsync(a, id, ct))).WithSummary("Withdraw a request before it's booked. Nothing is charged.");
        v1.MapPost("/bookings/{id:guid}/cancel", async (Guid id, ReasonRequest body, HttpContext http, BookingService bookings, CancellationToken ct) =>
            await CentreAction(http, ct, (c, a) => bookings.CancelAsync(a, id, body.Reason, ct))).WithSummary("Cancel: before the assessor starts the hold is released; after, they claim time and expenses so far.");
        v1.MapPost("/bookings/{id:guid}/approve-work", async (Guid id, HttpContext http, BookingService bookings, CancellationToken ct) =>
            await CentreAction(http, ct, (c, a) => bookings.ApproveWorkAsync(a, id, ct))).WithSummary("Approve submitted work now (otherwise it's approved when the review window closes).");
        v1.MapPost("/bookings/{id:guid}/query", async (Guid id, QueryRequest body, HttpContext http, BookingService bookings, CancellationToken ct) =>
            await CentreAction(http, ct, (c, a) => bookings.QueryAsync(a, id, body.Ground, body.Detail, ct)))
            .WithSummary($"Ask for a fix, on quality grounds only: {string.Join(", ", QueryGrounds.All.Select(g => g.Key))}.");
        v1.MapPost("/bookings/{id:guid}/rating", async (Guid id, RatingRequest body, HttpContext http, BookingService bookings, CancellationToken ct) =>
            await CentreAction(http, ct, (c, a) => bookings.RateAsync(a, id, body.Stars, body.Comment, ct)));

        // ---- Disputes (spec 11): peer review by an independent IQA ----
        v1.MapPost("/bookings/{id:guid}/outcome/accept", async (Guid id, HttpContext http, BookingService bookings, CancellationToken ct) =>
            await CentreAction(http, ct, (c, a) => bookings.AcceptOutcomeAsync(a, id, ct)))
            .WithSummary("Accept the automatic outcome now (when it went against the centre) instead of waiting for the dispute window to close.");
        v1.MapPost("/bookings/{id:guid}/dispute", async (Guid id, StatementRequest body, HttpContext http, DisputeService disputes, CancellationToken ct) =>
            await CentreAction(http, ct, async (c, a) => await disputes.RaiseAsync(a, id, body.Statement, ct)))
            .WithSummary("Send the automatic outcome to peer review by an independent IQA picked at random, with the centre's statement. Only when it went against the centre, within the dispute window. The IQA's decision is final; the side not upheld pays their fixed fee.");
        v1.MapPost("/bookings/{id:guid}/dispute/statements", async (Guid id, StatementRequest body, HttpContext http, DisputeService disputes, CancellationToken ct) =>
            await CentreAction(http, ct, (c, a) => disputes.AddStatementAsync(a, id, body.Statement, ct)))
            .WithSummary("Add to what the IQA reads (up to 3 statements per side) until they decide.");

        // ---- Results ----
        v1.MapGet("/bookings/{id:guid}/result", async (Guid id, HttpContext http, AssessDb db, CancellationToken ct) =>
        {
            var caller = await AuthAsync(http, ct);
            using var _ = DbScope.Use(DbScope.ForCentre(caller.CentreId!.Value));
            var b = await db.Bookings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw ApiProblem.NotFound("That booking");
            var results = await db.BookingResults.AsNoTracking().Where(r => r.BookingId == id).OrderBy(r => r.Round)
                .Select(r => new { r.Round, r.Decision, r.Feedback, hours_worked = r.HoursWorked, claim_pence = r.ClaimPence, submitted = r.CreatedUtc }).ToListAsync(ct);
            var receipts = await db.BookingDocuments.AsNoTracking().Where(d => d.BookingId == id && d.Kind == "receipt").Select(d => new { d.Id, d.Title }).ToListAsync(ct);
            return Results.Ok(new { booking_id = id, b.Reference, b.Status, results, receipts, captured_pence = b.CapturedPence });
        }).WithSummary("The assessor's decision, feedback, logged time and receipts, to put back in the learner's portfolio.");

        // ---- Account linking (spec 2) ----
        MapMessaging(v1);

        v1.MapPost("/account-links", async (LinkRequest body, HttpContext http, PartnerService partners, CancellationToken ct) =>
        {
            var caller = await AuthAsync(http, ct, centre: false);
            var link = await partners.LinkAccountAsync(caller.Partner, body.Code, body.ExternalUserId, body.Label ?? caller.Partner.Name, ct);
            return Results.Ok(new { link_id = link.Id, external_user_id = link.ExternalUserId, label = link.Label });
        }).WithSummary("Link a centre account in your system to the assessor's freelance account. Call it once the assessor, signed in to your system, types the code from their freelance portal.");
        v1.MapDelete("/account-links/{externalUserId}", async (string externalUserId, HttpContext http, PartnerService partners, CancellationToken ct) =>
        {
            var caller = await AuthAsync(http, ct, centre: false);
            await partners.UnlinkAccountAsync(caller.Partner, externalUserId, ct);
            return Results.NoContent();
        }).WithSummary("Remove a link (for example when the centre closes that account). The freelance account isn't affected.");
        v1.MapPost("/account-links/{externalUserId}/launch", async (string externalUserId, HttpContext http, PartnerService partners, CancellationToken ct) =>
        {
            var caller = await AuthAsync(http, ct, centre: false);
            return Results.Ok(new { url = await partners.LaunchAsync(caller.Partner, externalUserId, ct), expires_in_seconds = 120 });
        }).WithSummary("The switcher: a one-time link (2 minutes) that signs the linked assessor straight in to their freelance portal.");
    }

    private static async Task<IResult> CentreAction(HttpContext http, CancellationToken ct, Func<Caller, Actor, Task> action)
    {
        var caller = await AuthAsync(http, ct);
        using var _ = DbScope.Use(DbScope.ForCentre(caller.CentreId!.Value));
        var id = Guid.Parse((string)http.GetRouteValue("id")!);
        await action(caller, caller.Actor());
        return Results.Ok(await BookingJsonAsync(id, http, ct));
    }

    private static async Task<Caller> AuthAsync(HttpContext http, CancellationToken ct, bool centre = true)
    {
        var header = http.Request.Headers.Authorization.ToString();
        var key = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : http.Request.Headers["X-Api-Key"].ToString();
        var partners = http.RequestServices.GetRequiredService<PartnerService>();
        Partner? partner;
        using (DbScope.Use(DbScope.ForPlatform())) partner = await partners.AuthenticateAsync(key, ct);
        if (partner is null) throw new ApiProblem(401, "Not signed in", "Send a valid API key as 'Authorization: Bearer ea_…'.");
        if (!centre) return new Caller(partner, null);
        Guid centreId;
        using (DbScope.Use(DbScope.ForPlatform())) centreId = await partners.CentreForAsync(partner, http.Request.Headers["Ecordia-Centre"].ToString(), ct);
        return new Caller(partner, centreId);
    }

    private static object AssessorJson(AssessorCard c) => AssessorJson(c, null);

    /// <summary>favourite: whether the calling centre has them as a favourite (null when no centre was named).</summary>
    private static object AssessorJson(AssessorCard c, bool? favourite, int replyMin = 5)
    {
        var a = c.Assessor;
        return new
        {
            id = a.Id, name = a.DisplayName, headline = a.Headline, remote = a.Remote, in_person = a.InPerson, area = a.Postcode, travel_miles = a.TravelMiles,
            rates = new { hourly_pence = a.HourlyPence, per_assessment_pence = a.PerAssessmentPence, vat_registered = a.VatRegistered },
            expense_rates = new { mileage_pence = a.MileagePence, travel_hour_pence = a.TravelHourPence, day_pence = a.DayPence, half_day_pence = a.HalfDayPence },
            availability = a.Availability, capacity = a.Capacity,
            verification = new { status = a.Verification.Badge, first_verified_by = a.VerifiedByKind, first_verified = a.VerifiedUtc, confirmations = a.VerifiedCount, summary = a.Verification.Describe() },
            rating = new { average = a.Rating, count = a.RatingCount },
            jobs_completed = c.Completed, expired_documents = c.Expired,
            skills = c.Skills.Select(s => new { kind = s.Kind, code = s.Code, title = s.Title }),
            favourite,
            away = a.IsAway(Uk.Today(DateTime.UtcNow)) ? new { from = a.AwayFrom, until = a.AwayUntil, message = a.AwayMessage } : null,
            reply_time = a.ReplyMedianHours is { } rh && a.ReplyConversations >= replyMin ? new { median_working_hours = rh, text = MessageRules.ReplyTimeText(rh) } : null,
        };
    }

    private static async Task<object> BookingJsonAsync(Guid id, HttpContext http, CancellationToken ct)
    {
        var db = http.RequestServices.GetRequiredService<AssessDb>();
        var b = await db.Bookings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw ApiProblem.NotFound("That booking");
        var quotes = await db.Quotes.AsNoTracking().Include(q => q.Lines).Where(q => q.BookingId == id).OrderBy(q => q.Version).ToListAsync(ct);
        var dispute = await db.Disputes.AsNoTracking().Where(d => d.BookingId == id).OrderByDescending(d => d.CreatedUtc).FirstOrDefaultAsync(ct);
        return new
        {
            id = b.Id, reference = b.Reference, external_ref = b.ExternalRef, status = b.Status, status_label = BookingStatus.Label(b.Status), title = b.Title,
            assessor_id = b.AssessorId, mode = b.Mode, respond_by = b.RespondByUtc, approved = b.ApprovedUtc, started = b.StartedUtc, submitted = b.SubmittedUtc,
            review_ends = b.ReviewEndsUtc, fix_due = b.FixDueUtc, closed = b.ClosedUtc, hold_pence = b.HoldPence, captured_pence = b.CapturedPence, fee_pence = b.FeeTakenPence,
            allow_adding = b.AllowAdding, add_types = b.AddTypes.Split(',', StringSplitOptions.RemoveEmptyEntries),
            pending_outcome = b.PendingOutcome, dispute_window_ends = b.DisputeWindowEndsUtc,
            dispute = dispute is null ? null : new
            {
                raised_by = dispute.RaisedBy, automatic_outcome = dispute.AutomaticOutcome, status = dispute.Status, decision = dispute.Decision,
                reasons = dispute.DecisionReasons, decided = dispute.DecidedUtc, fee_paid_by = dispute.FeePaidBy, fee_pence = dispute.FeeTotalPence ?? dispute.FeePence,
            },
            quotes = quotes.Select(q => new
            {
                q.Version, q.Status, q.Note, q.Reason, subtotal_pence = q.SubtotalPence, vat_pence = q.VatPence, total_pence = q.TotalPence,
                booking_fee_pence = q.FeePence, booking_fee_vat_pence = q.FeeVatPence, hold_pence = q.HoldPence, booking_fee_waived = q.FeeWaived,
                lines = q.Lines.OrderBy(l => l.SortOrder).Select(l => new { l.Kind, l.Label, l.Quantity, unit_pence = l.UnitPence, amount_pence = l.AmountPence, claimed_quantity = l.ClaimedQuantity, claimed_pence = l.ClaimedPence }),
            }),
        };
    }
}
