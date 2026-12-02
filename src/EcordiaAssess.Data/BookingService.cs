using System.Text.Json;
using EcordiaAssess.Core;
using EcordiaAssess.Data.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EcordiaAssess.Data;

public sealed record EvidenceInput(string Title, string? ExternalId = null, string? LearnerRef = null, string? ViewUrl = null);

public sealed record BookingRequest(Guid AssessorId, string Title, string? Details, string? SkillKind, string? SkillCode, string Mode,
    string? Location, DateOnly? WantedBy, int LearnerCount, bool AllowAdding, IReadOnlyList<string> AddTypes,
    IReadOnlyList<EvidenceInput> Evidence, string? ExternalRef = null, string? RequestedByName = null);

public sealed record ClaimInput(Guid LineId, decimal Quantity, Upload? Receipt = null);

public sealed record SubmitInput(string? Decision, string? Feedback, IReadOnlyList<ClaimInput> Claims);

/// <summary>What approving a quote (or a quote change) did: placed the hold with the saved card, or needs the card.</summary>
public sealed record ApproveResult(bool Done, string? CheckoutUrl, string Message);

/// <summary>
/// The booking workflow (spec sections 5, 6 and 11). Every method checks who is acting and the booking's state; a
/// wrong step is an ApiProblem with words for the person. Each change is saved with its booking event, emails and the
/// partner's webhook in the same unit of work.
/// </summary>
public sealed class BookingService(AssessDb db, IPayments payments, SettingsService settings, Notifier notify,
    IOptions<SiteOptions> site, ILogger<BookingService> log, IncentiveService incentives, MessagingService messaging)
{
    private string Portal => site.Value.PortalUrl.TrimEnd('/');

    // -----------------------------------------------------------------------------------------------------------
    // Loading
    // -----------------------------------------------------------------------------------------------------------

    public async Task<Booking> LoadAsync(Guid id, Actor actor, CancellationToken ct)
    {
        var b = await db.Bookings.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw ApiProblem.NotFound("That booking");
        var allowed = actor.Type switch
        {
            "centre" => b.CentreId == actor.CentreId,
            "assessor" => b.AssessorId == actor.AssessorId,
            "partner" => b.CentreId == actor.CentreId,
            "platform" or "system" => true,
            _ => false,
        };
        if (!allowed) throw ApiProblem.NotFound("That booking");
        return b;
    }

    public Task<Quote?> CurrentQuoteAsync(Guid bookingId, CancellationToken ct) =>
        db.Quotes.Include(q => q.Lines.OrderBy(l => l.SortOrder)).Where(q => q.BookingId == bookingId).OrderByDescending(q => q.Version).FirstOrDefaultAsync(ct);

    public Task<Quote?> ApprovedQuoteAsync(Guid bookingId, CancellationToken ct) =>
        db.Quotes.Include(q => q.Lines.OrderBy(l => l.SortOrder)).Where(q => q.BookingId == bookingId && q.Status == "approved").OrderByDescending(q => q.Version).FirstOrDefaultAsync(ct);

    private void Event(Booking b, string type, string text, Actor actor)
    {
        db.BookingEvents.Add(new BookingEvent { BookingId = b.Id, CentreId = b.CentreId, AssessorId = b.AssessorId, Type = type, Text = text, Actor = actor.Name, CreatedUtc = DateTime.UtcNow });
        b.UpdatedUtc = DateTime.UtcNow;
    }

    private static void Require(bool ok, string message) { if (!ok) throw ApiProblem.Conflict(message); }

    // -----------------------------------------------------------------------------------------------------------
    // Request (centre or partner) — spec 5.1, 5.2
    // -----------------------------------------------------------------------------------------------------------

    public async Task<Booking> RequestAsync(Actor actor, Guid centreId, BookingRequest r, CancellationToken ct)
    {
        var centre = await db.Centres.FirstOrDefaultAsync(c => c.Id == centreId, ct) ?? throw ApiProblem.NotFound("The centre");
        Require(centre.SuspendedUtc is null, "Your centre's use of the marketplace is suspended. Speak to Ecordia.");
        Require(centre.MarketplaceTermsAcceptedUtc is not null, "Your centre's admin needs to accept the marketplace terms first (Centre settings).");
        var assessor = await db.Assessors.FirstOrDefaultAsync(a => a.Id == r.AssessorId, ct) ?? throw ApiProblem.NotFound("That assessor");
        Require(assessor.InSearch(DateTime.UtcNow), "That assessor isn't taking bookings at the moment.");
        if (await messaging.CannotContactAsync(centreId, assessor.Id, ct) is { } blocked) throw ApiProblem.Conflict(blocked);
        if (string.IsNullOrWhiteSpace(r.Title) || r.Title.Trim().Length > 200) throw ApiProblem.Invalid("Give the request a short title (up to 200 characters).");
        if (r.Mode is not ("remote" or "in_person")) throw ApiProblem.Invalid("Choose remote assessment or an in-person observation.");
        if (r.Mode == "remote" && r.Evidence.Count == 0) throw ApiProblem.Invalid("Choose the learner evidence to be assessed.");
        if (r.Mode == "in_person" && string.IsNullOrWhiteSpace(r.Location)) throw ApiProblem.Invalid("Say where the observation will be.");
        if (r.Mode == "in_person" && !assessor.InPerson) throw ApiProblem.Invalid("This assessor only assesses remotely.");
        if (r.Mode == "remote" && !assessor.Remote) throw ApiProblem.Invalid("This assessor only does in-person observations.");
        if (r.Evidence.Count > 200) throw ApiProblem.Invalid("A booking can include up to 200 pieces of evidence.");
        if (r.LearnerCount is < 1 or > 500) throw ApiProblem.Invalid("Enter how many learners (1 to 500).");
        if (r.SkillKind is not null && r.SkillCode is not null && !await db.Register.AnyAsync(x => x.Kind == r.SkillKind && x.Code == r.SkillCode, ct))
            throw ApiProblem.Invalid("That learning aim or standard isn't on the register.");
        var addTypes = r.AddTypes.Where(t => EvidenceTypes.All.Any(e => e.Key == t)).Distinct().ToList();
        if (actor.PartnerId is { } pid && r.ExternalRef is { } ext && await db.Bookings.AnyAsync(x => x.PartnerId == pid && x.ExternalRef == ext, ct))
            throw ApiProblem.Conflict("A booking with that reference already exists.");

        var times = await settings.TimesAsync(ct);
        var now = DateTime.UtcNow;
        var b = new Booking
        {
            Id = Guid.CreateVersion7(), Reference = References.NewBooking(), CentreId = centreId, AssessorId = assessor.Id,
            RequestedBy = actor.AccountId, RequestedByName = r.RequestedByName ?? actor.Name, PartnerId = actor.PartnerId, ExternalRef = r.ExternalRef,
            Status = BookingStatus.Requested, Title = r.Title.Trim(), Details = r.Details?.Trim(), SkillKind = r.SkillKind, SkillCode = r.SkillCode,
            Mode = r.Mode, Location = r.Location?.Trim(), WantedBy = r.WantedBy, LearnerCount = r.LearnerCount,
            AllowAdding = r.AllowAdding, AddTypes = r.AllowAdding ? string.Join(',', addTypes) : "",
            RespondByUtc = now.AddHours(times.RespondHours), CreatedUtc = now, UpdatedUtc = now,
        };
        db.Bookings.Add(b);
        var i = 0;
        foreach (var e in r.Evidence)
        {
            if (string.IsNullOrWhiteSpace(e.Title)) throw ApiProblem.Invalid("Every piece of evidence needs a title.");
            if (e.ViewUrl is { Length: > 0 } u && !(Uri.TryCreate(u, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http"))
                throw ApiProblem.Invalid("Evidence links must be web addresses.");
            db.BookingEvidence.Add(new BookingEvidence
            {
                Id = Guid.CreateVersion7(), BookingId = b.Id, CentreId = centreId, AssessorId = assessor.Id, ExternalId = e.ExternalId,
                LearnerRef = e.LearnerRef, Title = e.Title.Trim(), ViewUrl = e.ViewUrl, SortOrder = i++,
            });
        }
        Event(b, "requested", $"{b.RequestedByName} at {centre.Name} asked for a quote.", actor);
        // A booking request opens the pair's conversations (section 11.1): the booking's thread and the general one.
        await messaging.ForBookingAsync(b, actor.AccountId, ct);
        Audit.Add(db, actor.Type, actor.Name, "booking.requested", "booking", b.Id.ToString());
        await db.SaveChangesAsync(ct);
        await notify.ToAssessorAsync(b, "New assessment request",
            $"{EmailHtml.E(centre.Name)} would like a quote. Please reply by {b.RespondByUtc.ToLocalTime():dddd d MMMM, HH:mm} or the request lapses.", ct);
        return b;
    }

    /// <summary>Centre guidance, assessment strategy or standardisation records for the booking (spec 11 "Standardisation").</summary>
    public async Task AttachDocumentAsync(Actor actor, Guid bookingId, string kind, string title, Upload file, CancellationToken ct)
    {
        var b = await LoadAsync(bookingId, actor, ct);
        Require(actor.Type is "centre" or "partner", "Only the centre adds guidance.");
        Require(BookingStatus.IsOpen(b.Status) && b.StartedUtc is null, "Guidance can be added until the assessor starts.");
        if (kind is not ("guidance" or "strategy" or "standardisation")) throw ApiProblem.Invalid("Choose guidance, assessment strategy or standardisation record.");
        var f = Files.Store(db, file, b.AssessorId, b.CentreId);
        db.BookingDocuments.Add(new BookingDocument
        {
            Id = Guid.CreateVersion7(), BookingId = b.Id, CentreId = b.CentreId, AssessorId = b.AssessorId, Kind = kind,
            Title = string.IsNullOrWhiteSpace(title) ? file.FileName : title.Trim(), FileId = f.Id, CreatedUtc = DateTime.UtcNow,
        });
        b.GuidanceConfirmedUtc = null;   // new guidance must be read again
        Event(b, "guidance", $"Guidance added: {title}.", actor);
        await db.SaveChangesAsync(ct);
    }

    // -----------------------------------------------------------------------------------------------------------
    // Quote, decline, withdraw — spec 5.3
    // -----------------------------------------------------------------------------------------------------------

    public async Task<Quote> QuoteAsync(Actor actor, Guid bookingId, IReadOnlyList<QuoteLineInput> lines, string? note, CancellationToken ct)
    {
        var b = await LoadAsync(bookingId, actor, ct);
        Require(actor.Type == "assessor", "Only the assessor sends a quote.");
        Require(BookingActions.AssessorCanQuote(b.Status), "This request has already been answered.");
        Require(b.RespondByUtc > DateTime.UtcNow, "This request has lapsed.");
        var assessor = await db.Assessors.FirstAsync(a => a.Id == b.AssessorId, ct);
        Require(assessor.PayoutsReady, "Set up payouts (Your account › Payouts) before you send a quote, so you can be paid.");
        var quote = await NewQuoteAsync(b, assessor, lines, note, null, 1, ct);
        b.Status = BookingStatus.Quoted;
        Event(b, "quoted", $"{assessor.DisplayName} sent a quote: {Money.Format(quote.TotalPence)} for the work, {Money.Format(quote.HoldPence)} held on approval.", actor);
        Webhooks.Queue(db, b, Webhooks.QuoteSent, QuotePayload(quote));
        await db.SaveChangesAsync(ct);
        await notify.ToCentreAsync(b, "Quote received",
            $"{EmailHtml.E(assessor.DisplayName)} has sent a quote. Approve it and pay by card to book: this places a hold of {Money.Format(quote.HoldPence)}, not a charge.", ct);
        return quote;
    }

    private async Task<Quote> NewQuoteAsync(Booking b, Assessor assessor, IReadOnlyList<QuoteLineInput> lines, string? note, string? reason, int version, CancellationToken ct)
    {
        if (QuoteMaths.Problem(lines) is { } problem) throw ApiProblem.Invalid(problem);
        var fee = await settings.FeeAsync(ct);
        // Free bookings for centres (launch incentives, spec 4): no booking fee while the centre has free bookings
        // left; a quote change keeps whatever the approved quote had.
        var approved = version > 1 ? await ApprovedQuoteAsync(b.Id, ct) : null;
        var waived = approved?.FeeWaived ?? (await incentives.FreeBookingsAsync(b.CentreId, b.Id, ct)).Left > 0;
        if (waived) fee = new FeeSettings(0m, 0);
        var totals = QuoteMaths.Totals(lines, assessor.VatRate, fee);
        var q = new Quote
        {
            Id = Guid.CreateVersion7(), BookingId = b.Id, CentreId = b.CentreId, AssessorId = b.AssessorId, Version = version, Status = "sent",
            Note = note?.Trim(), Reason = reason?.Trim(), VatRate = assessor.VatRate, VatNumber = assessor.VatNumber,
            SubtotalPence = totals.SubtotalPence, VatPence = totals.VatPence, TotalPence = totals.TotalPence,
            FeePence = totals.FeePence, FeeVatPence = totals.FeeVatPence, HoldPence = totals.HoldPence,
            FeePercent = fee.Percent, FeeMinimumPence = fee.MinimumPence, FeeWaived = waived, CreatedUtc = DateTime.UtcNow,
        };
        var i = 0;
        foreach (var l in lines)
            q.Lines.Add(new QuoteLine
            {
                Id = Guid.CreateVersion7(), QuoteId = q.Id, CentreId = b.CentreId, AssessorId = b.AssessorId, Kind = l.Kind, Label = l.Label.Trim(),
                Quantity = l.Quantity, UnitPence = l.UnitPence, AmountPence = l.AmountPence, SortOrder = i++,
            });
        db.Quotes.Add(q);
        return q;
    }

    private static object QuotePayload(Quote q) => new
    {
        version = q.Version, subtotal_pence = q.SubtotalPence, vat_pence = q.VatPence, total_pence = q.TotalPence,
        booking_fee_pence = q.FeePence, booking_fee_vat_pence = q.FeeVatPence, hold_pence = q.HoldPence, reason = q.Reason,
        lines = q.Lines.OrderBy(l => l.SortOrder).Select(l => new { kind = l.Kind, label = l.Label, quantity = l.Quantity, unit_pence = l.UnitPence, amount_pence = l.AmountPence }),
    };

    public async Task DeclineAsync(Actor actor, Guid bookingId, string? reason, CancellationToken ct)
    {
        var b = await LoadAsync(bookingId, actor, ct);
        Require(actor.Type == "assessor", "Only the assessor can decline.");
        Require(BookingActions.AssessorCanDecline(b.Status), "This booking can't be declined now.");
        b.Status = BookingStatus.Declined;
        b.DeclineReason = reason?.Trim();
        b.ClosedUtc = DateTime.UtcNow;
        Event(b, "declined", "The assessor declined" + (string.IsNullOrWhiteSpace(reason) ? "." : $": {reason.Trim()}"), actor);
        Webhooks.Queue(db, b, Webhooks.Declined, new { reason = b.DeclineReason });
        await db.SaveChangesAsync(ct);
        await notify.ToCentreAsync(b, "Request declined", "The assessor can't take this one. You can search for another assessor.", ct);
    }

    public async Task WithdrawAsync(Actor actor, Guid bookingId, CancellationToken ct)
    {
        var b = await LoadAsync(bookingId, actor, ct);
        Require(actor.Type is "centre" or "partner", "Only the centre can withdraw a request.");
        Require(BookingActions.CentreCanWithdraw(b.Status), "This request can't be withdrawn now. Once booked, use Cancel.");
        b.Status = BookingStatus.Withdrawn;
        b.ClosedUtc = DateTime.UtcNow;
        b.CancelledBy = "centre";
        Event(b, "withdrawn", "The centre withdrew the request. Nothing was charged.", actor);
        Webhooks.Queue(db, b, Webhooks.Cancelled, new { before_booking = true });
        await db.SaveChangesAsync(ct);
        await notify.ToAssessorAsync(b, "Request withdrawn", "The centre has withdrawn this request. Nothing more is needed from you.", ct);
    }

    // -----------------------------------------------------------------------------------------------------------
    // Approve and pay: the card hold — spec 5.4
    // -----------------------------------------------------------------------------------------------------------

    public async Task<ApproveResult> ApproveQuoteAsync(Actor actor, Guid bookingId, string payerEmail, CancellationToken ct)
    {
        var b = await LoadAsync(bookingId, actor, ct);
        Require(actor.Type is "centre" or "partner", "Only the centre approves a quote.");
        var change = b.Status == BookingStatus.ChangeRequested;
        Require(BookingActions.CentreCanApproveQuote(b.Status) || change, "There's no quote to approve on this booking.");
        Require(payments.Available, "Card payments aren't available at the moment. Please try again later.");
        var quote = await CurrentQuoteAsync(b.Id, ct) ?? throw ApiProblem.NotFound("The quote");
        Require(quote.Status == "sent", "This quote has already been decided.");
        var centre = await db.Centres.FirstAsync(c => c.Id == b.CentreId, ct);
        var assessor = await db.Assessors.FirstAsync(a => a.Id == b.AssessorId, ct);
        Require(assessor.PayoutsReady && assessor.ConnectAccountId is not null, "The assessor's payouts aren't set up, so they can't be paid yet. They've been asked to finish it.");
        if (quote.FeeWaived && !change && (await incentives.FreeBookingsAsync(b.CentreId, b.Id, ct)).Left <= 0)
            throw ApiProblem.Conflict("Your free bookings have all been used since this quote was sent. Ask the assessor to send the quote again: it will include the booking fee.");
        var fee = quote.FeePence + quote.FeeVatPence;
        var description = $"{b.Title} ({b.Reference}) with {assessor.DisplayName}";

        // A saved card: hold straight away, no card form (the bank may still want the card holder).
        if (centre.StripeCustomerId is { } customer && centre.PaymentMethodId is { } pm)
        {
            var hold = await payments.PlaceHoldAsync(new OffSessionHold(b.Id, b.Reference, customer, pm, quote.HoldPence, fee, assessor.ConnectAccountId!, description), ct);
            if (hold.Placed)
            {
                await HoldPlacedAsync(b, quote, hold.PaymentIntentId!, actor, ct);
                return new ApproveResult(true, null, change
                    ? $"Quote change approved. The hold on your card is now {Money.Format(quote.HoldPence)}."
                    : $"Booked. {Money.Format(quote.HoldPence)} is held on your card: you're charged only for the work done.");
            }
            if (!hold.NeedsCard) throw ApiProblem.Conflict($"Your card was declined: {hold.Problem}");
        }

        var start = await payments.StartHoldAsync(new HoldCheckout(b.Id, b.Reference, centre.StripeCustomerId, payerEmail, quote.HoldPence, fee,
            assessor.ConnectAccountId!, description,
            $"{Portal}/Centre/Bookings/{b.Id}?handler=Paid&session={{CHECKOUT_SESSION_ID}}", $"{Portal}/Centre/Bookings/{b.Id}?payment=cancelled"), ct);
        db.PendingCheckouts.Add(new PendingCheckout { Id = Guid.CreateVersion7(), Kind = "hold", BookingId = b.Id, StripeSessionId = start.SessionId, CreatedUtc = DateTime.UtcNow });
        await db.SaveChangesAsync(ct);
        return new ApproveResult(false, start.Url, "Pay by card to place the hold.");
    }

    /// <summary>The centre came back from the card page (or Stripe's webhook said so).</summary>
    public async Task<bool> ConfirmHoldCheckoutAsync(string sessionId, CancellationToken ct)
    {
        var pending = await db.PendingCheckouts.FirstOrDefaultAsync(p => p.StripeSessionId == sessionId && p.Kind == "hold", ct);
        if (pending is null || pending.CompletedUtc is not null) return pending is not null;
        var read = await payments.ReadCheckoutAsync(sessionId, ct);
        if (!read.Complete || read.PaymentIntentId is null) return false;
        var b = await db.Bookings.FirstAsync(x => x.Id == pending.BookingId, ct);
        var quote = await CurrentQuoteAsync(b.Id, ct);
        pending.CompletedUtc = DateTime.UtcNow;
        var centre = await db.Centres.FirstAsync(c => c.Id == b.CentreId, ct);
        centre.StripeCustomerId ??= read.CustomerId;
        if (read.PaymentMethodId is not null) centre.PaymentMethodId = read.PaymentMethodId;
        if (quote is null || quote.Status != "sent" || b.Status is not (BookingStatus.Quoted or BookingStatus.ChangeRequested))
        {
            // Paid for something no longer waiting (withdrawn meanwhile): let the hold go.
            await payments.ReleaseAsync(read.PaymentIntentId, ct);
            await db.SaveChangesAsync(ct);
            return true;
        }
        await HoldPlacedAsync(b, quote, read.PaymentIntentId, new Actor("centre", "The centre", CentreId: b.CentreId), ct);
        return true;
    }

    private async Task HoldPlacedAsync(Booking b, Quote quote, string paymentIntentId, Actor actor, CancellationToken ct)
    {
        var change = b.Status == BookingStatus.ChangeRequested;
        if (change && b.PaymentIntentId is { } old && old != paymentIntentId) await payments.ReleaseAsync(old, ct);
        foreach (var q in await db.Quotes.Where(x => x.BookingId == b.Id && x.Status == "approved").ToListAsync(ct)) q.Status = "replaced";
        quote.Status = "approved";
        quote.DecidedUtc = DateTime.UtcNow;
        b.PaymentIntentId = paymentIntentId;
        b.HoldPence = quote.HoldPence;
        b.HoldPlacedUtc = DateTime.UtcNow;
        var assessor = await db.Assessors.FirstAsync(a => a.Id == b.AssessorId, ct);
        if (change)
        {
            b.Status = b.StartedUtc is null ? BookingStatus.Approved : BookingStatus.InProgress;
            Event(b, "change_approved", $"The centre approved quote change {quote.Version}. The hold is now {Money.Format(quote.HoldPence)}.", actor);
            Webhooks.Queue(db, b, Webhooks.QuoteChangeApproved, QuotePayload(quote));
            await db.SaveChangesAsync(ct);
            await notify.ToAssessorAsync(b, "Quote change approved", $"The centre approved your quote change. You can carry on: up to {Money.Format(quote.TotalPence)} can now be paid.", ct);
            return;
        }
        b.Status = BookingStatus.Approved;
        b.ApprovedUtc = DateTime.UtcNow;
        Event(b, "approved", $"Booked. {Money.Format(quote.HoldPence)} is held on the centre's card (a hold, not a charge).", actor);
        var account = await db.Accounts.AsNoTracking().FirstAsync(a => a.Id == assessor.AccountId, ct);
        // The e-portfolio gives the assessor time-limited, view-only access to the chosen evidence (spec 10).
        Webhooks.Queue(db, b, Webhooks.Confirmed, new
        {
            assessor = new { id = assessor.Id, name = assessor.DisplayName, email = assessor.ContactEmail ?? account.Email },
            allow_adding = b.AllowAdding, add_types = b.AddTypes.Split(',', StringSplitOptions.RemoveEmptyEntries),
            evidence = await db.BookingEvidence.Where(e => e.BookingId == b.Id).OrderBy(e => e.SortOrder).Select(e => new { e.ExternalId, e.LearnerRef, e.Title }).ToListAsync(ct),
            quote = QuotePayload(quote),
        });
        await db.SaveChangesAsync(ct);
        await notify.ToAssessorAsync(b, "Booking confirmed",
            "The centre approved your quote and the money is held. Read the centre's guidance, then press Start. You can now see the centre's contact details and open the evidence.", ct);
        await notify.ToCentreAsync(b, "Booking confirmed",
            $"{EmailHtml.E(assessor.DisplayName)} is booked. {Money.Format(quote.HoldPence)} is held on your card: you're charged only for the work done, after your review window.", ct);
    }

    // -----------------------------------------------------------------------------------------------------------
    // Doing the work — spec 5.5, 6
    // -----------------------------------------------------------------------------------------------------------

    public async Task StartAsync(Actor actor, Guid bookingId, bool guidanceRead, CancellationToken ct)
    {
        var b = await LoadAsync(bookingId, actor, ct);
        Require(actor.Type == "assessor", "Only the assessor starts the work.");
        Require(BookingActions.AssessorCanStart(b.Status), "This booking can't be started now.");
        var hasGuidance = await db.BookingDocuments.AnyAsync(d => d.BookingId == b.Id && d.Kind != "receipt", ct);
        if (hasGuidance && !guidanceRead) throw ApiProblem.Invalid("Confirm you've read the centre's guidance before you start.");
        if (hasGuidance) b.GuidanceConfirmedUtc = DateTime.UtcNow;
        b.Status = BookingStatus.InProgress;
        b.StartedUtc = DateTime.UtcNow;
        Event(b, "started", hasGuidance ? "The assessor confirmed they've read the centre's guidance and started." : "The assessor started.", actor);
        Webhooks.Queue(db, b, Webhooks.Started);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>More hours or unexpected expenses: a quote change the centre approves (spec 5.5).</summary>
    public async Task<Quote> RequestChangeAsync(Actor actor, Guid bookingId, IReadOnlyList<QuoteLineInput> lines, string reason, CancellationToken ct)
    {
        var b = await LoadAsync(bookingId, actor, ct);
        Require(actor.Type == "assessor", "Only the assessor asks for a quote change.");
        Require(BookingActions.AssessorCanChangeQuote(b.Status), "A quote change can't be asked for now.");
        if (string.IsNullOrWhiteSpace(reason)) throw ApiProblem.Invalid("Say why the quote needs to change.");
        var current = await ApprovedQuoteAsync(b.Id, ct) ?? throw ApiProblem.NotFound("The approved quote");
        var assessor = await db.Assessors.FirstAsync(a => a.Id == b.AssessorId, ct);
        var quote = await NewQuoteAsync(b, assessor, lines, null, reason, current.Version + 1, ct);
        Require(quote.HoldPence > current.HoldPence, "A quote change is for more than the approved quote. Anything less is simply claimed when you submit.");
        b.Status = BookingStatus.ChangeRequested;
        Event(b, "change_requested", $"The assessor asked for a quote change to {Money.Format(quote.TotalPence)}: {reason.Trim()}", actor);
        Webhooks.Queue(db, b, Webhooks.QuoteChange, QuotePayload(quote));
        await db.SaveChangesAsync(ct);
        await notify.ToCentreAsync(b, "Quote change to approve",
            $"The assessor needs more than was quoted: {EmailHtml.E(reason.Trim())}. If you approve, the hold on your card goes up to {Money.Format(quote.HoldPence)}.", ct);
        return quote;
    }

    public async Task RefuseChangeAsync(Actor actor, Guid bookingId, string? reason, CancellationToken ct)
    {
        var b = await LoadAsync(bookingId, actor, ct);
        Require(actor.Type is "centre" or "partner", "Only the centre decides a quote change.");
        Require(BookingActions.CentreCanApproveChange(b.Status), "There's no quote change waiting.");
        var quote = await CurrentQuoteAsync(b.Id, ct);
        if (quote is { Status: "sent" }) { quote.Status = "refused"; quote.DecidedUtc = DateTime.UtcNow; }
        b.Status = b.StartedUtc is null ? BookingStatus.Approved : BookingStatus.InProgress;
        Event(b, "change_refused", "The centre didn't approve the quote change" + (string.IsNullOrWhiteSpace(reason) ? "." : $": {reason.Trim()}") + " The approved quote stands.", actor);
        await db.SaveChangesAsync(ct);
        await notify.ToAssessorAsync(b, "Quote change not approved", "The centre didn't approve the change. The approved quote stands: only work within it can be paid.", ct);
    }

    /// <summary>The assessor opens a piece of evidence: logged, only while the booking is open, through the partner's signed link.</summary>
    public async Task<string?> OpenEvidenceAsync(Actor actor, Guid bookingId, Guid evidenceId, string? ip, CancellationToken ct)
    {
        var b = await LoadAsync(bookingId, actor, ct);
        var ev = await db.BookingEvidence.FirstOrDefaultAsync(e => e.Id == evidenceId && e.BookingId == b.Id, ct) ?? throw ApiProblem.NotFound("That evidence");
        if (actor.Type == "assessor")
            Require(BookingStatus.EvidenceOpen.Contains(b.Status), "The evidence opens once the booking is confirmed, and closes when the work is submitted or the booking ends.");
        db.AccessLogs.Add(new AccessLog { BookingId = b.Id, CentreId = b.CentreId, AssessorId = b.AssessorId, AccountId = actor.AccountId, What = "evidence", ItemId = ev.Id, Ip = ip, CreatedUtc = DateTime.UtcNow });
        await db.SaveChangesAsync(ct);
        if (ev.ViewUrl is null) return null;
        if (actor.Type != "assessor") return ev.ViewUrl;
        // Signed with the secret of the e-portfolio that sent the booking or, for one made in the portal, the centre's
        // connected e-portfolio, so it can check who is opening the evidence and what they may add.
        var partnerId = b.PartnerId ?? await db.CentreConnections.AsNoTracking()
            .Where(c => c.CentreId == b.CentreId && c.ConnectedUtc != null && c.RevokedUtc == null).OrderByDescending(c => c.ConnectedUtc).Select(c => c.PartnerId).FirstOrDefaultAsync(ct);
        if (partnerId is null) return ev.ViewUrl;
        var secret = await db.Partners.AsNoTracking().Where(p => p.Id == partnerId).Select(p => p.WebhookSecret).FirstAsync(ct);
        return EvidenceLinks.Signed(ev.ViewUrl, secret, b, ev, DateTime.UtcNow.AddMinutes(30));
    }

    public async Task<StoredFile> OpenDocumentAsync(Actor actor, Guid bookingId, Guid documentId, string? ip, CancellationToken ct)
    {
        var b = await LoadAsync(bookingId, actor, ct);
        var doc = await db.BookingDocuments.FirstOrDefaultAsync(d => d.Id == documentId && d.BookingId == b.Id, ct) ?? throw ApiProblem.NotFound("That document");
        db.AccessLogs.Add(new AccessLog { BookingId = b.Id, CentreId = b.CentreId, AssessorId = b.AssessorId, AccountId = actor.AccountId, What = doc.Kind, ItemId = doc.Id, Ip = ip, CreatedUtc = DateTime.UtcNow });
        await db.SaveChangesAsync(ct);
        return await db.Files.AsNoTracking().FirstAsync(f => f.Id == doc.FileId, ct);
    }

    // -----------------------------------------------------------------------------------------------------------
    // Submitting, reviewing, paying — spec 6, 11
    // -----------------------------------------------------------------------------------------------------------

    /// <summary>The decision, feedback and what's claimed against each quote line (actual time; receipts).</summary>
    public async Task SubmitAsync(Actor actor, Guid bookingId, SubmitInput input, CancellationToken ct)
    {
        var b = await LoadAsync(bookingId, actor, ct);
        Require(actor.Type == "assessor", "Only the assessor submits work.");
        var claimOnly = b.Status == BookingStatus.CancelClaim;
        Require(BookingActions.AssessorCanSubmit(b.Status) || claimOnly, "Work can't be submitted on this booking now.");
        if (!claimOnly)
        {
            if (input.Decision is null || !Decisions.IsValid(input.Decision)) throw ApiProblem.Invalid("Choose your assessment decision.");
            if (string.IsNullOrWhiteSpace(input.Feedback) || input.Feedback.Trim().Length < 20) throw ApiProblem.Invalid("Write your feedback for the learner (at least a sentence or two).");
        }
        var quote = await ApprovedQuoteAsync(b.Id, ct) ?? throw ApiProblem.NotFound("The approved quote");
        var claims = input.Claims.ToDictionary(c => c.LineId);
        var receipts = await db.BookingDocuments.Where(d => d.BookingId == b.Id && d.Kind == "receipt").Select(d => d.QuoteLineId).ToListAsync(ct);
        var claimLines = new List<ClaimLine>();
        foreach (var line in quote.Lines)
        {
            var c = claims.GetValueOrDefault(line.Id);
            var qty = c?.Quantity ?? 0;
            if (qty < 0) throw ApiProblem.Invalid($"\"{line.Label}\": enter 0 or more.");
            if (qty > line.Quantity) throw ApiProblem.Invalid($"\"{line.Label}\": you can claim up to {line.Quantity:0.##}. For more, ask for a quote change first.");
            var hasReceipt = receipts.Contains(line.Id);
            if (c?.Receipt is { } upload)
            {
                var f = Files.Store(db, upload, b.AssessorId, b.CentreId);
                db.BookingDocuments.Add(new BookingDocument { Id = Guid.CreateVersion7(), BookingId = b.Id, CentreId = b.CentreId, AssessorId = b.AssessorId, Kind = "receipt", Title = $"Receipt: {line.Label}", FileId = f.Id, QuoteLineId = line.Id, CreatedUtc = DateTime.UtcNow });
                hasReceipt = true;
            }
            claimLines.Add(new ClaimLine(line.Id, line.Kind, line.Quantity, line.UnitPence, qty, hasReceipt));
        }
        var settlement = Settle.Work(claimLines, quote.VatRate, quote.Fee, b.HoldPence ?? quote.HoldPence);
        foreach (var line in quote.Lines)
        {
            var (q, p) = settlement.Lines[line.Id];
            line.ClaimedQuantity = q;
            line.ClaimedPence = p;
        }
        var hours = quote.Lines.Where(l => l.Kind == LineKinds.Hourly).Sum(l => l.ClaimedQuantity ?? 0);
        var now = DateTime.UtcNow;
        var times = await settings.TimesAsync(ct);
        var wasFix = b.Status == BookingStatus.FixRequested;
        if (!claimOnly)
        {
            var round = await db.BookingResults.CountAsync(r => r.BookingId == b.Id, ct) + 1;
            db.BookingResults.Add(new BookingResult
            {
                Id = Guid.CreateVersion7(), BookingId = b.Id, CentreId = b.CentreId, AssessorId = b.AssessorId, Round = round,
                Decision = input.Decision!, Feedback = input.Feedback!.Trim(), HoursWorked = hours > 0 ? hours : null, ClaimPence = settlement.WorkPence, CreatedUtc = now,
            });
        }
        var unpaidExpenses = claimLines.Count(l => LineKinds.NeedsReceipt(l.Kind) && l.ClaimedQuantity > 0 && !l.HasReceipt);
        b.SubmittedUtc = now;
        var result = claimOnly ? null : new { decision = input.Decision, feedback = input.Feedback!.Trim(), hours_worked = hours > 0 ? hours : (decimal?)null };
        if (wasFix)
        {
            // The automatic rule (spec 11): the fix made within the time allowed is paid in full, once the centre has
            // had its chance to send it to peer review.
            var query = await db.BookingQueries.Where(q => q.BookingId == b.Id && q.ClosedUtc == null).FirstOrDefaultAsync(ct);
            if (query is not null) { query.Outcome = "fixed"; query.ClosedUtc = now; }
            Webhooks.Queue(db, b, Webhooks.Submitted, new { result, claim_pence = settlement.WorkPence, round = 2 });
            await OutcomePendingAsync(b, Outcomes.Pay, actor, ct);
            return;
        }
        b.Status = BookingStatus.Submitted;
        b.ReviewEndsUtc = WorkingDays.AddUtc(now, times.ReviewWorkingDays);
        Event(b, claimOnly ? "claimed" : "submitted",
            (claimOnly ? $"The assessor claimed {Money.Format(settlement.WorkPence)} for work so far." : $"The assessor submitted their decision and feedback, claiming {Money.Format(settlement.WorkPence)}.")
            + (unpaidExpenses > 0 ? $" {unpaidExpenses} expense{(unpaidExpenses == 1 ? " has" : "s have")} no receipt, so won't be paid." : ""), actor);
        Webhooks.Queue(db, b, Webhooks.Submitted, new
        {
            result, claim_pence = settlement.WorkPence, review_ends = b.ReviewEndsUtc, cancelled_claim = claimOnly,
            lines = quote.Lines.Select(l => new { l.Kind, l.Label, claimed_quantity = l.ClaimedQuantity, claimed_pence = l.ClaimedPence }),
        });
        await db.SaveChangesAsync(ct);
        await notify.ToCentreAsync(b, claimOnly ? "Claim for work so far" : "Work submitted",
            $"The assessor has {(claimOnly ? "claimed for the work done before you cancelled" : "submitted their decision and feedback")}. You have until {b.ReviewEndsUtc.Value.ToLocalTime():dddd d MMMM, HH:mm} to query time, receipts or quality. After that the charge of {Money.Format(settlement.CapturePence)} is approved automatically.", ct);
    }

    /// <summary>The centre queries submitted work on quality grounds (never because it disagrees with the outcome).</summary>
    public async Task QueryAsync(Actor actor, Guid bookingId, string ground, string detail, CancellationToken ct)
    {
        var b = await LoadAsync(bookingId, actor, ct);
        Require(actor.Type is "centre" or "partner", "Only the centre can query work.");
        Require(BookingActions.CentreCanReview(b.Status) && b.ReviewEndsUtc > DateTime.UtcNow, "The review window for this work has closed.");
        if (!QueryGrounds.IsValid(ground)) throw ApiProblem.Invalid("Choose the quality reason. Disagreeing with the decision, such as 'not yet competent', isn't a reason to query.");
        if (string.IsNullOrWhiteSpace(detail) || detail.Trim().Length < 20) throw ApiProblem.Invalid("Say what needs putting right, so the assessor can fix it.");
        Require(!await db.BookingQueries.AnyAsync(q => q.BookingId == b.Id, ct), "The assessor has already had their one chance to put this work right.");
        var times = await settings.TimesAsync(ct);
        db.BookingQueries.Add(new BookingQuery
        {
            Id = Guid.CreateVersion7(), BookingId = b.Id, CentreId = b.CentreId, AssessorId = b.AssessorId, Ground = ground, Detail = detail.Trim(),
            RaisedBy = actor.AccountId, CreatedUtc = DateTime.UtcNow,
        });
        b.Status = BookingStatus.FixRequested;
        b.FixDueUtc = WorkingDays.AddUtc(DateTime.UtcNow, times.FixWorkingDays);
        Event(b, "queried", $"The centre asked for a fix ({QueryGrounds.Label(ground)}): {detail.Trim()}", actor);
        Webhooks.Queue(db, b, Webhooks.FixRequested, new { ground, detail = detail.Trim(), fix_due = b.FixDueUtc });
        await db.SaveChangesAsync(ct);
        await notify.ToAssessorAsync(b, "A fix is needed",
            $"The centre has asked you to put something right ({EmailHtml.E(QueryGrounds.Label(ground))}). Fix it by {b.FixDueUtc.Value.ToLocalTime():dddd d MMMM, HH:mm} to be paid in full; if not, the centre is refunded.", ct);
    }

    public async Task ApproveWorkAsync(Actor actor, Guid bookingId, CancellationToken ct)
    {
        var b = await LoadAsync(bookingId, actor, ct);
        Require(actor.Type is "centre" or "partner", "Only the centre approves the work.");
        Require(BookingActions.CentreCanReview(b.Status), "There's no submitted work waiting for approval.");
        Event(b, "work_approved", "The centre approved the work.", actor);
        await CompleteAsync(b, actor, ct);
    }

    /// <summary>Takes the actual amount (never more than the hold), pays the assessor and Ecordia, makes the invoices.</summary>
    public async Task CompleteAsync(Booking b, Actor actor, CancellationToken ct)
    {
        var quote = await ApprovedQuoteAsync(b.Id, ct) ?? throw ApiProblem.NotFound("The approved quote");
        var settlement = Settle.Work(quote.Lines.Select(l => new ClaimLine(l.Id, l.Kind, l.Quantity, l.UnitPence, l.ClaimedQuantity ?? 0, true)).ToList(),
            quote.VatRate, quote.Fee, b.HoldPence ?? quote.HoldPence);
        // Lines already hold what's payable (receipt rule applied on submission), so HasReceipt=true here.
        // Everything that could fail is prepared first (invoices, numbers); then the card is charged; then it's saved.
        // A capture repeated after a failed save is harmless (Stripe's idempotency key; the simulated Stripe allows it).
        await AddInvoicesAsync(b, quote, settlement, ct);
        if (b.PaymentIntentId is { } pi) await payments.CaptureAsync(pi, settlement.CapturePence, settlement.FeePence, ct);
        var now = DateTime.UtcNow;
        b.Status = BookingStatus.Completed;
        b.CapturedPence = settlement.CapturePence;
        b.FeeTakenPence = settlement.FeePence;
        b.ClosedUtc = now;
        b.AccessEndsUtc = now;
        Event(b, "paid", $"Paid: {Money.Format(settlement.CapturePence)} taken from the card ({Money.Format(settlement.WorkPence)} to the assessor, {Money.Format(settlement.FeePence)} Ecordia's booking fee). The rest of the hold is released.", actor);
        Webhooks.Queue(db, b, Webhooks.Paid, new { captured_pence = settlement.CapturePence, assessor_pence = settlement.WorkPence, fee_pence = settlement.FeePence });
        Webhooks.Queue(db, b, Webhooks.AccessEnded);
        await db.SaveChangesAsync(ct);
        await notify.ToAssessorAsync(b, "Payment on its way", $"The centre has been charged and {Money.Format(settlement.WorkPence)} is being paid out to you through Stripe. Please rate the centre.", ct);
        await notify.ToCentreAsync(b, "Booking complete", $"{Money.Format(settlement.CapturePence)} has been taken from your card and the rest of the hold released. Your invoices are on the booking. Please rate the assessor.", ct);
    }

    private async Task AddInvoicesAsync(Booking b, Quote quote, Settlement s, CancellationToken ct)
    {
        var centre = await db.Centres.AsNoTracking().FirstAsync(c => c.Id == b.CentreId, ct);
        var assessor = await db.Assessors.AsNoTracking().FirstAsync(a => a.Id == b.AssessorId, ct);
        var workLines = quote.Lines.Where(l => (l.ClaimedPence ?? 0) > 0)
            .Select(l => new InvoiceLine(l.Label, l.ClaimedQuantity ?? 0, l.UnitPence, l.ClaimedPence ?? 0)).ToList();
        var now = DateTime.UtcNow;
        db.Invoices.Add(new Invoice
        {
            Id = Guid.CreateVersion7(), Number = await NextInvoiceNumberAsync(ct), Kind = "work", BookingId = b.Id, CentreId = b.CentreId, AssessorId = b.AssessorId,
            FromName = assessor.DisplayName, FromVatNumber = quote.VatNumber, ToName = centre.Name,
            BeforeVatPence = s.Totals.SubtotalPence, VatPence = s.WorkPence - s.Totals.SubtotalPence, TotalPence = s.WorkPence,
            LinesJson = JsonSerializer.Serialize(workLines), IssuedUtc = now,
        });
        if (s.FeePence > 0)
        {
            var feeBefore = Money.Round(s.FeePence / (1 + Money.VatRate));
            db.Invoices.Add(new Invoice
            {
                Id = Guid.CreateVersion7(), Number = await NextInvoiceNumberAsync(ct), Kind = "booking_fee", BookingId = b.Id, CentreId = b.CentreId, AssessorId = b.AssessorId,
                FromName = "Ecordia Ltd", FromVatNumber = null, ToName = centre.Name,
                BeforeVatPence = feeBefore, VatPence = s.FeePence - feeBefore, TotalPence = s.FeePence,
                LinesJson = JsonSerializer.Serialize(new[] { new InvoiceLine($"Ecordia Assess booking fee, {b.Reference}", 1, feeBefore, feeBefore) }), IssuedUtc = now,
            });
        }
    }

    private async Task<string> NextInvoiceNumberAsync(CancellationToken ct)
    {
        // Straight to the connection: EF wraps raw queries in a sub-query, where NEXT VALUE FOR isn't allowed.
        var conn = db.Database.GetDbConnection();
        var opened = conn.State != System.Data.ConnectionState.Open;
        if (opened) await conn.OpenAsync(ct);
        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT NEXT VALUE FOR asm.InvoiceNumber";
            if (db.Database.CurrentTransaction is { } tx) cmd.Transaction = tx.GetDbTransaction();
            return $"EA-{Convert.ToInt32(await cmd.ExecuteScalarAsync(ct))}";
        }
        finally { if (opened) await conn.CloseAsync(); }
    }

    /// <summary>The fix wasn't made in time (run by the jobs): the automatic outcome is a refund, once the assessor has had their chance to send it to peer review.</summary>
    public async Task FixMissedAsync(Booking b, CancellationToken ct)
    {
        var query = await db.BookingQueries.Where(q => q.BookingId == b.Id && q.ClosedUtc == null).FirstOrDefaultAsync(ct);
        if (query is not null) { query.Outcome = "not_fixed"; query.ClosedUtc = DateTime.UtcNow; }
        await OutcomePendingAsync(b, Outcomes.Refund, Actor.System, ct);
    }

    /// <summary>
    /// The automatic rule has decided. The hold stays; the side it went against has the dispute window to send it to
    /// an independent IQA for peer review (or accept it at once). If neither, the jobs apply it when the window closes.
    /// </summary>
    private async Task OutcomePendingAsync(Booking b, string outcome, Actor actor, CancellationToken ct)
    {
        var days = await settings.IntAsync(SettingsService.DisputeWindowDays, 3, ct);
        b.Status = BookingStatus.OutcomePending;
        b.PendingOutcome = outcome;
        b.DisputeWindowEndsUtc = WorkingDays.AddUtc(DateTime.UtcNow, days);
        var when = b.DisputeWindowEndsUtc.Value.ToLocalTime().ToString("dddd d MMMM, HH:mm");
        Event(b, "outcome_pending", outcome == Outcomes.Pay
            ? $"The assessor made the fix in time, so they're paid in full on {when}, unless the centre sends it to peer review by an independent IQA before then."
            : $"The fix wasn't made in time, so the centre is refunded on {when}, unless the assessor sends it to peer review by an independent IQA before then.", actor);
        Webhooks.Queue(db, b, Webhooks.OutcomePending, new { outcome, dispute_window_ends = b.DisputeWindowEndsUtc });
        await db.SaveChangesAsync(ct);
        var fee = Money.Format(await settings.IntAsync(SettingsService.DisputeFee, 2500, ct));
        if (outcome == Outcomes.Pay)
        {
            await notify.ToCentreAsync(b, "The fix is in", $"The assessor made the fix in time, so they'll be paid in full on {when}. If you think the work still isn't right, you can send it to peer review by an independent IQA before then; whoever the IQA doesn't uphold pays their {fee} fee plus any VAT.", ct);
            await notify.ToAssessorAsync(b, "Fix received", $"You made the fix in time, so you'll be paid in full on {when}, unless the centre sends it to peer review first.", ct);
        }
        else
        {
            await notify.ToAssessorAsync(b, "The fix wasn't made in time", $"The centre will be refunded on {when}. If you think that's wrong, you can send it to peer review by an independent IQA before then; whoever the IQA doesn't uphold pays their {fee} fee plus any VAT.", ct);
            await notify.ToCentreAsync(b, "Refund on its way", $"The assessor didn't make the fix in time, so the hold on your card will be released on {when}, unless the assessor sends it to peer review first.", ct);
        }
    }

    /// <summary>The side the outcome went against accepts it now, rather than waiting for the window to close.</summary>
    public async Task AcceptOutcomeAsync(Actor actor, Guid bookingId, CancellationToken ct)
    {
        var b = await LoadAsync(bookingId, actor, ct);
        Require(b.Status == BookingStatus.OutcomePending && b.PendingOutcome is not null, "There's no outcome waiting on this booking.");
        var side = actor.Type is "partner" ? "centre" : actor.Type;
        Require(Outcomes.DisputedBy(b.PendingOutcome!) == side, "Only the side the outcome went against can accept it early.");
        Event(b, "outcome_accepted", $"The {side} accepted the outcome.", actor);
        await ApplyOutcomeAsync(b, b.PendingOutcome!, actor, ct);
    }

    /// <summary>Puts an outcome into effect: pay the assessor for the work claimed, or release the hold.</summary>
    public async Task ApplyOutcomeAsync(Booking b, string outcome, Actor actor, CancellationToken ct)
    {
        b.PendingOutcome = null;
        b.DisputeWindowEndsUtc = null;
        if (outcome == Outcomes.Pay) await CompleteAsync(b, actor, ct);
        else await RefundAsync(b, actor, ct);
    }

    /// <summary>The centre is refunded: the hold is released in full.</summary>
    public async Task RefundAsync(Booking b, Actor actor, CancellationToken ct)
    {
        if (b.PaymentIntentId is { } pi) await payments.ReleaseAsync(pi, ct);
        b.Status = BookingStatus.Refunded;
        b.ClosedUtc = DateTime.UtcNow;
        b.AccessEndsUtc = DateTime.UtcNow;
        b.CapturedPence = 0;
        Event(b, "refunded", "The centre is refunded: the hold on its card was released in full.", actor);
        Webhooks.Queue(db, b, Webhooks.Refunded);
        Webhooks.Queue(db, b, Webhooks.AccessEnded);
        await db.SaveChangesAsync(ct);
        await notify.ToCentreAsync(b, "Hold released", "Nothing has been charged for this booking and the hold on your card is released.", ct);
        await notify.ToAssessorAsync(b, "Booking closed without payment", "The centre has been refunded for this booking.", ct);
    }

    // -----------------------------------------------------------------------------------------------------------
    // Cancelling — spec 11
    // -----------------------------------------------------------------------------------------------------------

    public async Task CancelAsync(Actor actor, Guid bookingId, string? reason, CancellationToken ct)
    {
        var b = await LoadAsync(bookingId, actor, ct);
        Require(actor.Type is "centre" or "partner" or "platform", "Only the centre can cancel a booking.");
        if (BookingActions.CentreCanWithdraw(b.Status)) { await WithdrawAsync(actor, bookingId, ct); return; }
        Require(BookingActions.CentreCanCancel(b.Status), "This booking can't be cancelled now.");
        var why = string.IsNullOrWhiteSpace(reason) ? "" : $": {reason.Trim()}";
        b.CancelledBy = actor.Type;
        var pendingChange = await db.Quotes.Where(q => q.BookingId == b.Id && q.Status == "sent").ToListAsync(ct);
        foreach (var q in pendingChange) { q.Status = "refused"; q.DecidedUtc = DateTime.UtcNow; }
        if (b.StartedUtc is null)
        {
            if (b.PaymentIntentId is { } pi) await payments.ReleaseAsync(pi, ct);
            b.Status = BookingStatus.Cancelled;
            b.ClosedUtc = DateTime.UtcNow;
            b.AccessEndsUtc = DateTime.UtcNow;
            b.CapturedPence = 0;
            Event(b, "cancelled", $"The centre cancelled before the work started{why}. The hold was released in full.", actor);
            Webhooks.Queue(db, b, Webhooks.Cancelled, new { paid_for_work_so_far = false });
            Webhooks.Queue(db, b, Webhooks.AccessEnded);
            await db.SaveChangesAsync(ct);
            await notify.ToAssessorAsync(b, "Booking cancelled", "The centre cancelled before you started, so the booking is closed.", ct);
            return;
        }
        var times = await settings.TimesAsync(ct);
        b.Status = BookingStatus.CancelClaim;
        b.FixDueUtc = WorkingDays.AddUtc(DateTime.UtcNow, times.FixWorkingDays);
        b.AccessEndsUtc = DateTime.UtcNow;
        Event(b, "cancelled", $"The centre cancelled after the work started{why}. The assessor claims their time and expenses so far.", actor);
        Webhooks.Queue(db, b, Webhooks.Cancelled, new { paid_for_work_so_far = true });
        Webhooks.Queue(db, b, Webhooks.AccessEnded);
        await db.SaveChangesAsync(ct);
        await notify.ToAssessorAsync(b, "Booking cancelled: claim your time",
            $"The centre cancelled after you started. Claim your time and expenses so far by {b.FixDueUtc.Value.ToLocalTime():dddd d MMMM}: you're paid for them (receipts needed for expenses).", ct);
    }

    /// <summary>A cancellation claim not made in time: nothing is taken. Run by the jobs.</summary>
    public async Task CloseUnclaimedAsync(Booking b, CancellationToken ct)
    {
        if (b.PaymentIntentId is { } pi) await payments.ReleaseAsync(pi, ct);
        b.Status = BookingStatus.Cancelled;
        b.ClosedUtc = DateTime.UtcNow;
        b.CapturedPence = 0;
        Event(b, "cancelled", "No claim was made for the work so far, so the hold was released.", Actor.System);
        await db.SaveChangesAsync(ct);
    }

    // -----------------------------------------------------------------------------------------------------------
    // Ratings — spec 6
    // -----------------------------------------------------------------------------------------------------------

    public async Task RateAsync(Actor actor, Guid bookingId, int stars, string? comment, CancellationToken ct)
    {
        var b = await LoadAsync(bookingId, actor, ct);
        Require(BookingActions.CentreCanRate(b.Status), "Ratings open once the booking is finished.");
        if (stars is < 1 or > 5) throw ApiProblem.Invalid("Choose 1 to 5 stars.");
        var from = actor.Type == "assessor" ? "assessor" : "centre";
        Require(!await db.Ratings.AnyAsync(r => r.BookingId == b.Id && r.From == from, ct), "You've already rated this booking.");
        db.Ratings.Add(new Rating { Id = Guid.CreateVersion7(), BookingId = b.Id, CentreId = b.CentreId, AssessorId = b.AssessorId, From = from, Stars = (byte)stars, Comment = comment?.Trim(), CreatedUtc = DateTime.UtcNow });
        if (from == "centre")
        {
            var a = await db.Assessors.FirstAsync(x => x.Id == b.AssessorId, ct);
            a.RatingCount++;
            a.RatingTotal += stars;
        }
        Event(b, "rated", $"The {from} left a {stars}-star rating.", actor);
        await db.SaveChangesAsync(ct);
    }

    // -----------------------------------------------------------------------------------------------------------
    // Holds expire at the card issuer after about 7 days: place a fresh one (spec decision noted in the README)
    // -----------------------------------------------------------------------------------------------------------

    public async Task RenewHoldAsync(Booking b, CancellationToken ct)
    {
        var centre = await db.Centres.FirstAsync(c => c.Id == b.CentreId, ct);
        var assessor = await db.Assessors.FirstAsync(a => a.Id == b.AssessorId, ct);
        var quote = await ApprovedQuoteAsync(b.Id, ct);
        if (quote is null || centre.StripeCustomerId is null || centre.PaymentMethodId is null || assessor.ConnectAccountId is null) return;
        var hold = await payments.PlaceHoldAsync(new OffSessionHold(b.Id, b.Reference, centre.StripeCustomerId, centre.PaymentMethodId,
            b.HoldPence ?? quote.HoldPence, quote.FeePence + quote.FeeVatPence, assessor.ConnectAccountId, b.Title), ct);
        if (hold.Placed)
        {
            if (b.PaymentIntentId is { } old) await payments.ReleaseAsync(old, ct);
            b.PaymentIntentId = hold.PaymentIntentId;
            b.HoldPlacedUtc = DateTime.UtcNow;
            Event(b, "hold_renewed", "The card hold was renewed (card holds last about a week).", Actor.System);
        }
        else
        {
            b.HoldPlacedUtc = DateTime.UtcNow;   // try again tomorrow, and tell the centre
            Event(b, "hold_failed", "The card hold couldn't be renewed. The centre has been asked to pay again.", Actor.System);
            log.LogWarning("Hold renewal failed for {Booking}: {Problem}", b.Reference, hold.Problem);
            await notify.ToCentreAsync(b, "Please confirm your card", "We couldn't renew the hold on your card for this booking. Open the booking and use Pay again so the assessor can be paid.", ct);
        }
        await db.SaveChangesAsync(ct);
    }
}

public sealed record InvoiceLine(string Label, decimal Quantity, int UnitPence, int AmountPence);

/// <summary>
/// The secure, time-limited link to a piece of evidence in the partner's e-portfolio (spec 10 "Evidence access"). The
/// partner checks the token with its webhook secret: booking, assessor, evidence id, what may be added, and expiry.
/// </summary>
public static class EvidenceLinks
{
    /// <param name="reviewerId">An IQA reviewing a dispute: view only, never adding evidence.</param>
    public static string Signed(string viewUrl, string secret, Booking b, BookingEvidence ev, DateTime expiresUtc, Guid? reviewerId = null)
    {
        var payload = JsonSerializer.Serialize(new
        {
            booking = b.Id, reference = b.Reference, assessor = b.AssessorId, evidence = ev.ExternalId, learner = ev.LearnerRef,
            add = reviewerId is null && b.AllowAdding, types = reviewerId is null ? b.AddTypes : "", reviewer = reviewerId,
            exp = new DateTimeOffset(expiresUtc).ToUnixTimeSeconds(),
        });
        var body = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(payload)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var token = $"{body}.{Secrets.Hmac(secret, body)}";
        return viewUrl + (viewUrl.Contains('?') ? "&" : "?") + "assess_token=" + Uri.EscapeDataString(token);
    }

    /// <summary>For partners (and the practice e-portfolio): the token's contents, or null when it's forged or expired.</summary>
    public static JsonElement? Read(string token, string secret)
    {
        var parts = token.Split('.');
        if (parts.Length != 2 || !Secrets.SameHex(parts[1], Secrets.Hmac(secret, parts[0]))) return null;
        var b64 = parts[0].Replace('-', '+').Replace('_', '/');
        b64 = b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '=');
        using var doc = JsonDocument.Parse(Convert.FromBase64String(b64));
        var root = doc.RootElement.Clone();
        return root.GetProperty("exp").GetInt64() < DateTimeOffset.UtcNow.ToUnixTimeSeconds() ? null : root;
    }
}
