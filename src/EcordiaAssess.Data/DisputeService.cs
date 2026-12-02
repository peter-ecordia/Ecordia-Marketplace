using EcordiaAssess.Core;
using EcordiaAssess.Data.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace EcordiaAssess.Data;

/// <summary>What an IQA sees when invited to review, or reviewing, a dispute.</summary>
public sealed record ReviewCase(Dispute Dispute, DisputeInvite Invite, Booking Booking, string CentreName, string CentreKind, string AssessorName,
    RegisterEntry? Skill, Quote? Quote, List<BookingResult> Results, BookingQuery? Query, List<DisputeStatement> Statements,
    List<BookingDocument> Documents, List<BookingEvidence> Evidence);

/// <summary>
/// Disputes and peer review by an independent IQA (spec 11). Ecordia isn't involved in deciding: the automatic rules
/// apply first, then the side the outcome went against can send it to an IQA picked at random from the marketplace,
/// whose decision is final and who is paid a fixed fee by the losing side. The hold stays in place until it's resolved.
///
/// An IQA is eligible when they've opted in, are listed and Verified (badge not suspended), hold an IQA qualification
/// and have payouts set up; and are independent: not the booking's assessor, never booked by that centre, and not
/// asked before for this dispute. Those who assess the booking's standard or learning aim are preferred.
/// </summary>
public sealed class DisputeService(AssessDb db, BookingService bookings, IPayments payments, SettingsService settings, Notifier notify,
    ILogger<DisputeService> log)
{
    private static void Require(bool ok, string message) { if (!ok) throw ApiProblem.Conflict(message); }

    private static string SideOf(Actor actor) => actor.Type == "assessor" ? "assessor" : "centre";

    private void Event(Booking b, string type, string text, string actor) =>
        db.BookingEvents.Add(new BookingEvent { BookingId = b.Id, CentreId = b.CentreId, AssessorId = b.AssessorId, Type = type, Text = text, Actor = actor, CreatedUtc = DateTime.UtcNow });

    // -----------------------------------------------------------------------------------------------------------
    // The two sides
    // -----------------------------------------------------------------------------------------------------------

    /// <summary>The side the automatic outcome went against sends it to peer review, with their statement.</summary>
    public async Task<Dispute> RaiseAsync(Actor actor, Guid bookingId, string? statement, CancellationToken ct)
    {
        var b = await bookings.LoadAsync(bookingId, actor, ct);
        Require(actor.Type is "centre" or "partner" or "assessor", "Only the centre or the assessor can ask for peer review.");
        Require(b.Status == BookingStatus.OutcomePending && b.PendingOutcome is not null, "Peer review is only for an outcome waiting to go through.");
        Require(b.DisputeWindowEndsUtc > DateTime.UtcNow, "The time to ask for peer review has passed.");
        var side = SideOf(actor);
        Require(Outcomes.DisputedBy(b.PendingOutcome!) == side, "The outcome went your way, so there's nothing for you to dispute.");
        if (string.IsNullOrWhiteSpace(statement) || statement.Trim().Length < 30)
            throw ApiProblem.Invalid("Explain to the IQA why the outcome is wrong (a few sentences): they decide on what both sides say and the work itself.");
        if (statement.Length > 4000) throw ApiProblem.Invalid("Keep your statement to 4,000 characters.");

        using var _ = DbScope.Use(DbScope.ForPlatform());
        var d = new Dispute
        {
            Id = Guid.CreateVersion7(), BookingId = b.Id, CentreId = b.CentreId, AssessorId = b.AssessorId, RaisedBy = side, RaisedByAccount = actor.AccountId,
            AutomaticOutcome = b.PendingOutcome!, Status = DisputeStatus.FindingReviewer, FeePence = await settings.IntAsync(SettingsService.DisputeFee, 2500, ct),
            CreatedUtc = DateTime.UtcNow,
        };
        db.Disputes.Add(d);
        db.DisputeStatements.Add(new DisputeStatement { Id = Guid.CreateVersion7(), DisputeId = d.Id, CentreId = b.CentreId, AssessorId = b.AssessorId, From = side, AccountId = actor.AccountId, Text = statement.Trim(), CreatedUtc = DateTime.UtcNow });
        var tracked = await db.Bookings.FirstAsync(x => x.Id == b.Id, ct);
        tracked.Status = BookingStatus.Disputed;
        tracked.DisputeWindowEndsUtc = null;
        tracked.UpdatedUtc = DateTime.UtcNow;
        Event(tracked, "disputed", $"The {side} sent the outcome ({Outcomes.Label(d.AutomaticOutcome).ToLowerInvariant()}) to peer review by an independent IQA. The hold stays in place until they decide.", actor.Name);
        Webhooks.Queue(db, tracked, Webhooks.Disputed, new { raised_by = side, automatic_outcome = d.AutomaticOutcome, fee_pence = d.FeePence });
        Audit.Add(db, actor.Type, actor.Name, "dispute.raised", "booking", b.Id.ToString());
        await db.SaveChangesAsync(ct);
        var other = side == "centre" ? "the centre" : "the assessor";
        if (side == "centre")
            await notify.ToAssessorAsync(tracked, "Sent to peer review", $"The centre has sent the outcome to peer review by an independent IQA. Add your own statement for the IQA on the booking. The hold stays in place until they decide.", ct);
        else
            await notify.ToCentreAsync(tracked, "Sent to peer review", $"The assessor has sent the outcome to peer review by an independent IQA. Add your own statement for the IQA on the booking. The hold stays in place until they decide.", ct);
        await PickReviewerAsync(d, ct);
        return d;
    }

    /// <summary>Either side adds to what the IQA reads, until the IQA decides (up to 3 statements each).</summary>
    public async Task AddStatementAsync(Actor actor, Guid bookingId, string? text, CancellationToken ct)
    {
        var b = await bookings.LoadAsync(bookingId, actor, ct);
        Require(b.Status == BookingStatus.Disputed, "Statements can be added only while the booking is with peer review.");
        if (string.IsNullOrWhiteSpace(text) || text.Trim().Length < 10) throw ApiProblem.Invalid("Write your statement for the IQA.");
        if (text.Length > 4000) throw ApiProblem.Invalid("Keep your statement to 4,000 characters.");
        using var _ = DbScope.Use(DbScope.ForPlatform());
        var d = await db.Disputes.Where(x => x.BookingId == b.Id && x.Status != DisputeStatus.Decided).OrderByDescending(x => x.CreatedUtc).FirstOrDefaultAsync(ct)
            ?? throw ApiProblem.NotFound("The dispute");
        var side = SideOf(actor);
        Require(await db.DisputeStatements.CountAsync(s => s.DisputeId == d.Id && s.From == side, ct) < 3, "You've added 3 statements already: the IQA has what you've said.");
        db.DisputeStatements.Add(new DisputeStatement { Id = Guid.CreateVersion7(), DisputeId = d.Id, CentreId = b.CentreId, AssessorId = b.AssessorId, From = side, AccountId = actor.AccountId, Text = text.Trim(), CreatedUtc = DateTime.UtcNow });
        var tracked = await db.Bookings.FirstAsync(x => x.Id == b.Id, ct);
        Event(tracked, "statement", $"The {side} added a statement for the IQA.", actor.Name);
        await db.SaveChangesAsync(ct);
        if (d.ReviewerId is { } rid)
            await notify.ToAssessorAccountAsync(rid, $"New statement in the dispute you're reviewing ({b.Reference})", $"<p>The {side} has added a statement.</p>", $"/Assessor/Reviews/{d.Id}", "Open the review", ct);
    }

    public Task<Dispute?> CurrentAsync(Guid bookingId, CancellationToken ct) =>
        db.Disputes.AsNoTracking().Where(d => d.BookingId == bookingId).OrderByDescending(d => d.CreatedUtc).FirstOrDefaultAsync(ct);

    // -----------------------------------------------------------------------------------------------------------
    // Picking an IQA at random
    // -----------------------------------------------------------------------------------------------------------

    /// <summary>The IQAs who could review this booking's dispute (independent, verified, opted in), excluding those asked before.</summary>
    public async Task<List<ReviewerCandidate>> CandidatesAsync(Booking b, IReadOnlyCollection<Guid> exclude, CancellationToken ct)
    {
        using var _ = DbScope.Use(DbScope.ForPlatform());
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now);
        var workedForCentre = db.Bookings.Where(x => x.CentreId == b.CentreId).Select(x => x.AssessorId);
        var sector = b.SkillCode is null ? null : await db.Register.AsNoTracking().Where(r => r.Kind == b.SkillKind && r.Code == b.SkillCode).Select(r => r.SectorSubjectArea).FirstOrDefaultAsync(ct);
        var rows = await db.Assessors.AsNoTracking()
            .Where(a => a.ReviewsDisputes && a.Status == AssessorStatus.Listed
                && ((a.PaidUntilUtc != null && a.PaidUntilUtc > now) || (a.ArrangedUntil != null && a.ArrangedUntil >= today))
                && a.VerifiedUtc != null && a.BadgeSuspendedUtc == null && a.PayoutsReady && a.ConnectAccountId != null
                && a.Id != b.AssessorId && !workedForCentre.Contains(a.Id) && !exclude.Contains(a.Id)
                // Away with "pause my peer reviews" ticked (section 11.9 and 9.8).
                && !(a.AwayPausesReviews && a.AwayFrom != null && a.AwayUntil != null && a.AwayFrom <= today && a.AwayUntil >= today)
                && db.Qualifications.Any(q => q.AssessorId == a.Id && q.Kind == "iqa"))
            .Select(a => new
            {
                a.Id,
                Match = b.SkillCode != null && db.AssessorSkills.Any(s => s.AssessorId == a.Id && s.Kind == b.SkillKind && s.Code == b.SkillCode),
                Sector = sector != null && db.AssessorSkills.Any(s => s.AssessorId == a.Id && db.Register.Any(r => r.Kind == s.Kind && r.Code == s.Code && r.SectorSubjectArea == sector)),
            }).ToListAsync(ct);
        return rows.Select(r => new ReviewerCandidate(r.Id, r.Match, r.Sector)).ToList();
    }

    private async Task PickReviewerAsync(Dispute d, CancellationToken ct)
    {
        using var _ = DbScope.Use(DbScope.ForPlatform());
        var tracked = await db.Disputes.FirstAsync(x => x.Id == d.Id, ct);
        var b = await db.Bookings.FirstAsync(x => x.Id == tracked.BookingId, ct);
        var asked = await db.DisputeInvites.Where(i => i.DisputeId == tracked.Id).Select(i => i.ReviewerId).ToListAsync(ct);
        var pick = ReviewerPick.Choose(await CandidatesAsync(b, asked, ct));
        if (pick is not { } reviewerId)
        {
            var first = tracked.Status != DisputeStatus.NoReviewer;
            tracked.Status = DisputeStatus.NoReviewer;
            if (first) Event(b, "no_reviewer", "No independent IQA is available yet. Ecordia Assess keeps looking as IQAs join; the hold stays in place.", "Ecordia Assess");
            await db.SaveChangesAsync(ct);
            if (first)
                await notify.ToEcordiaAsync($"No IQA available for a dispute ({b.Reference})", "<p>No eligible, independent IQA could be found for this dispute. It keeps trying as IQAs opt in. Ecordia doesn't decide disputes, but more IQAs may need encouraging to review.</p>", "/Platform/Disputes", ct);
            return;
        }
        var hours = await settings.IntAsync(SettingsService.ReviewerAcceptHours, 48, ct);
        var invite = new DisputeInvite { Id = Guid.CreateVersion7(), DisputeId = tracked.Id, ReviewerId = reviewerId, Status = "invited", RespondByUtc = DateTime.UtcNow.AddHours(hours), CreatedUtc = DateTime.UtcNow };
        db.DisputeInvites.Add(invite);
        tracked.Status = DisputeStatus.FindingReviewer;
        Event(b, "reviewer_invited", "An independent IQA, picked at random, has been asked to review it.", "Ecordia Assess");
        await db.SaveChangesAsync(ct);
        var reviewer = await db.Assessors.AsNoTracking().FirstAsync(a => a.Id == reviewerId, ct);
        var fee = ReviewFee.For(tracked.FeePence, reviewer.VatRate);
        await notify.ToAssessorAccountAsync(reviewerId, "Can you review a dispute?",
            $"<p>You've been picked at random to review a dispute between a centre and an assessor as an independent IQA. The fee is {Money.Format(fee.TotalPence)}{(fee.VatPence > 0 ? " including VAT" : "")}, paid by whichever side you don't uphold, and your decision is final.</p><p>Please accept or decline by {invite.RespondByUtc.ToLocalTime():dddd d MMMM, HH:mm}. Decline if you know either side.</p>",
            $"/Assessor/Reviews/{tracked.Id}", "Accept or decline", ct);
    }

    // -----------------------------------------------------------------------------------------------------------
    // The IQA
    // -----------------------------------------------------------------------------------------------------------

    private async Task<(Dispute D, DisputeInvite Invite, Booking B)> LoadForReviewerAsync(Actor reviewer, Guid disputeId, CancellationToken ct)
    {
        Require(reviewer.Type == "assessor" && reviewer.AssessorId is not null, "Only the IQA asked can do that.");
        using var _ = DbScope.Use(DbScope.ForPlatform());
        var d = await db.Disputes.FirstOrDefaultAsync(x => x.Id == disputeId, ct) ?? throw ApiProblem.NotFound("That review");
        var invite = await db.DisputeInvites.Where(i => i.DisputeId == d.Id && i.ReviewerId == reviewer.AssessorId).OrderByDescending(i => i.CreatedUtc).FirstOrDefaultAsync(ct)
            ?? throw ApiProblem.NotFound("That review");
        var b = await db.Bookings.FirstAsync(x => x.Id == d.BookingId, ct);
        return (d, invite, b);
    }

    public async Task<ReviewCase> CaseAsync(Actor reviewer, Guid disputeId, CancellationToken ct)
    {
        var (d, invite, b) = await LoadForReviewerAsync(reviewer, disputeId, ct);
        using var _ = DbScope.Use(DbScope.ForPlatform());
        var centre = await db.Centres.AsNoTracking().FirstAsync(c => c.Id == b.CentreId, ct);
        var assessor = await db.Assessors.AsNoTracking().FirstAsync(a => a.Id == b.AssessorId, ct);
        var full = invite.Status is "accepted" or "decided";   // the work itself only once they've accepted
        return new ReviewCase(d, invite, b, centre.Name, centre.Kind, assessor.DisplayName,
            b.SkillCode is null ? null : await db.Register.AsNoTracking().FirstOrDefaultAsync(r => r.Kind == b.SkillKind && r.Code == b.SkillCode, ct),
            await bookings.ApprovedQuoteAsync(b.Id, ct),
            full ? await db.BookingResults.AsNoTracking().Where(r => r.BookingId == b.Id).OrderBy(r => r.Round).ToListAsync(ct) : [],
            await db.BookingQueries.AsNoTracking().Where(q => q.BookingId == b.Id).OrderByDescending(q => q.CreatedUtc).FirstOrDefaultAsync(ct),
            full ? await db.DisputeStatements.AsNoTracking().Where(s => s.DisputeId == d.Id).OrderBy(s => s.CreatedUtc).ToListAsync(ct) : [],
            full ? await db.BookingDocuments.AsNoTracking().Where(x => x.BookingId == b.Id).OrderBy(x => x.CreatedUtc).ToListAsync(ct) : [],
            full ? await db.BookingEvidence.AsNoTracking().Where(e => e.BookingId == b.Id).OrderBy(e => e.SortOrder).ToListAsync(ct) : []);
    }

    /// <summary>Every review an IQA has been asked to do, newest first.</summary>
    public async Task<List<(DisputeInvite Invite, Dispute Dispute, Booking Booking)>> MyReviewsAsync(Guid reviewerId, CancellationToken ct)
    {
        using var _ = DbScope.Use(DbScope.ForPlatform());
        var rows = await (from i in db.DisputeInvites.AsNoTracking() join d in db.Disputes.AsNoTracking() on i.DisputeId equals d.Id join b in db.Bookings.AsNoTracking() on d.BookingId equals b.Id
                          where i.ReviewerId == reviewerId orderby i.CreatedUtc descending select new { i, d, b }).Take(200).ToListAsync(ct);
        return rows.Select(r => (r.i, r.d, r.b)).ToList();
    }

    public async Task AcceptAsync(Actor reviewer, Guid disputeId, CancellationToken ct)
    {
        var (d, invite, b) = await LoadForReviewerAsync(reviewer, disputeId, ct);
        Require(invite.Status == "invited" && invite.RespondByUtc > DateTime.UtcNow, "This invitation has ended.");
        using var _ = DbScope.Use(DbScope.ForPlatform());
        var trackedInvite = await db.DisputeInvites.FirstAsync(i => i.Id == invite.Id, ct);
        var tracked = await db.Disputes.FirstAsync(x => x.Id == d.Id, ct);
        var booking = await db.Bookings.FirstAsync(x => x.Id == b.Id, ct);
        var me = await db.Assessors.AsNoTracking().FirstAsync(a => a.Id == reviewer.AssessorId, ct);
        var account = await db.Accounts.AsNoTracking().FirstAsync(a => a.Id == me.AccountId, ct);
        trackedInvite.Status = "accepted";
        trackedInvite.DecideByUtc = WorkingDays.AddUtc(DateTime.UtcNow, await settings.IntAsync(SettingsService.ReviewerDecideDays, 5, ct));
        tracked.ReviewerId = me.Id;
        tracked.Status = DisputeStatus.WithReviewer;
        tracked.FeeVatRate = me.VatRate;
        Event(booking, "reviewer_accepted", $"An independent IQA accepted the review and will decide by {trackedInvite.DecideByUtc.Value.ToLocalTime():dddd d MMMM}.", "Ecordia Assess");
        // The e-portfolio gives the IQA view-only access to the booking's evidence, as it did the assessor.
        Webhooks.Queue(db, booking, Webhooks.ReviewerAssigned, new
        {
            reviewer = new { id = me.Id, name = me.DisplayName, email = me.ContactEmail ?? account.Email },
            evidence = await db.BookingEvidence.Where(e => e.BookingId == booking.Id).OrderBy(e => e.SortOrder).Select(e => new { e.ExternalId, e.LearnerRef, e.Title }).ToListAsync(ct),
            decide_by = trackedInvite.DecideByUtc,
        });
        Audit.Add(db, "assessor", reviewer.Name, "dispute.reviewer_accepted", "dispute", d.Id.ToString());
        await db.SaveChangesAsync(ct);
        foreach (var to in new[] { "centre", "assessor" })
        {
            var text = $"An independent IQA has accepted the review and will decide by {trackedInvite.DecideByUtc.Value.ToLocalTime():dddd d MMMM}. You can still add a statement on the booking.";
            if (to == "centre") await notify.ToCentreAsync(booking, "An IQA is reviewing it", text, ct); else await notify.ToAssessorAsync(booking, "An IQA is reviewing it", text, ct);
        }
    }

    public async Task DeclineAsync(Actor reviewer, Guid disputeId, string? reason, CancellationToken ct)
    {
        var (d, invite, _) = await LoadForReviewerAsync(reviewer, disputeId, ct);
        Require(invite.Status is "invited" or "accepted" && d.Status != DisputeStatus.Decided, "This review has ended.");
        using var _scope = DbScope.Use(DbScope.ForPlatform());
        var trackedInvite = await db.DisputeInvites.FirstAsync(i => i.Id == invite.Id, ct);
        var wasAccepted = trackedInvite.Status == "accepted";
        trackedInvite.Status = "declined";
        trackedInvite.DeclineReason = reason?.Trim();
        if (wasAccepted) await RemoveReviewerAsync(d.Id, "The IQA stepped down from the review.", ct);
        Audit.Add(db, "assessor", reviewer.Name, "dispute.reviewer_declined", "dispute", d.Id.ToString(), reason);
        await db.SaveChangesAsync(ct);
        await PickReviewerAsync(d, ct);
    }

    private async Task RemoveReviewerAsync(Guid disputeId, string why, CancellationToken ct)
    {
        var tracked = await db.Disputes.FirstAsync(x => x.Id == disputeId, ct);
        var booking = await db.Bookings.FirstAsync(x => x.Id == tracked.BookingId, ct);
        if (tracked.ReviewerId is { } old) Webhooks.Queue(db, booking, Webhooks.ReviewerRemoved, new { reviewer = new { id = old } });
        tracked.ReviewerId = null;
        tracked.FeeVatRate = null;
        tracked.Status = DisputeStatus.FindingReviewer;
        Event(booking, "reviewer_replaced", why + " Another independent IQA is being picked at random.", "Ecordia Assess");
    }

    /// <summary>Opens a piece of the booking's evidence for the IQA: logged, view only, through the e-portfolio's signed link.</summary>
    public async Task<string?> OpenEvidenceAsync(Actor reviewer, Guid disputeId, Guid evidenceId, string? ip, CancellationToken ct)
    {
        var (d, invite, b) = await LoadForReviewerAsync(reviewer, disputeId, ct);
        Require(invite.Status == "accepted" && d.Status == DisputeStatus.WithReviewer, "The evidence opens once you accept the review, and closes when you decide.");
        using var _ = DbScope.Use(DbScope.ForPlatform());
        var ev = await db.BookingEvidence.AsNoTracking().FirstOrDefaultAsync(e => e.Id == evidenceId && e.BookingId == b.Id, ct) ?? throw ApiProblem.NotFound("That evidence");
        db.AccessLogs.Add(new AccessLog { BookingId = b.Id, CentreId = b.CentreId, AssessorId = b.AssessorId, AccountId = reviewer.AccountId, What = "review_evidence", ItemId = ev.Id, Ip = ip, CreatedUtc = DateTime.UtcNow });
        await db.SaveChangesAsync(ct);
        if (ev.ViewUrl is null) return null;
        var partnerId = b.PartnerId ?? await db.CentreConnections.AsNoTracking()
            .Where(c => c.CentreId == b.CentreId && c.ConnectedUtc != null && c.RevokedUtc == null).OrderByDescending(c => c.ConnectedUtc).Select(c => c.PartnerId).FirstOrDefaultAsync(ct);
        if (partnerId is null) return ev.ViewUrl;
        var secret = await db.Partners.AsNoTracking().Where(p => p.Id == partnerId).Select(p => p.WebhookSecret).FirstAsync(ct);
        return EvidenceLinks.Signed(ev.ViewUrl, secret, b, ev, DateTime.UtcNow.AddMinutes(30), reviewer.AssessorId);
    }

    public async Task<StoredFile> OpenDocumentAsync(Actor reviewer, Guid disputeId, Guid documentId, string? ip, CancellationToken ct)
    {
        var (d, invite, b) = await LoadForReviewerAsync(reviewer, disputeId, ct);
        Require(invite.Status is "accepted" or "decided", "Documents open once you accept the review.");
        using var _ = DbScope.Use(DbScope.ForPlatform());
        var doc = await db.BookingDocuments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == documentId && x.BookingId == b.Id, ct) ?? throw ApiProblem.NotFound("That document");
        db.AccessLogs.Add(new AccessLog { BookingId = b.Id, CentreId = b.CentreId, AssessorId = b.AssessorId, AccountId = reviewer.AccountId, What = "review_" + doc.Kind, ItemId = doc.Id, Ip = ip, CreatedUtc = DateTime.UtcNow });
        await db.SaveChangesAsync(ct);
        return await db.Files.AsNoTracking().FirstAsync(f => f.Id == doc.FileId, ct);
    }

    /// <summary>
    /// The IQA's decision, which is final: upholding the assessor pays them in full; upholding the centre refunds it.
    /// The side not upheld pays the IQA's fee by card; if that can't be taken, it's recorded as owed and Ecordia is told.
    /// </summary>
    public async Task DecideAsync(Actor reviewer, Guid disputeId, string? decision, string? reasons, CancellationToken ct)
    {
        var (d, invite, _) = await LoadForReviewerAsync(reviewer, disputeId, ct);
        Require(invite.Status == "accepted" && d.Status == DisputeStatus.WithReviewer, "This review isn't open for a decision.");
        Require(invite.DecideByUtc is null || invite.DecideByUtc > DateTime.UtcNow, "The time to decide has passed, so the review has gone to another IQA.");
        if (decision is not ("assessor" or "centre")) throw ApiProblem.Invalid("Choose who you uphold: the assessor (paid in full) or the centre (refunded).");
        if (string.IsNullOrWhiteSpace(reasons) || reasons.Trim().Length < 50) throw ApiProblem.Invalid("Give your reasons (at least a few sentences): both sides see them, and your decision is final.");

        using var _ = DbScope.Use(DbScope.ForPlatform());
        var tracked = await db.Disputes.FirstAsync(x => x.Id == d.Id, ct);
        var trackedInvite = await db.DisputeInvites.FirstAsync(i => i.Id == invite.Id, ct);
        var booking = await db.Bookings.FirstAsync(x => x.Id == tracked.BookingId, ct);
        var me = await db.Assessors.AsNoTracking().FirstAsync(a => a.Id == reviewer.AssessorId, ct);
        tracked.Decision = decision;
        tracked.DecisionReasons = reasons.Trim();
        tracked.DecidedUtc = DateTime.UtcNow;
        tracked.Status = DisputeStatus.Decided;
        trackedInvite.Status = "decided";
        var loser = Outcomes.Loser(decision);
        var fee = ReviewFee.For(tracked.FeePence, tracked.FeeVatRate ?? me.VatRate);
        tracked.FeePaidBy = loser;
        tracked.FeeTotalPence = fee.TotalPence;
        Event(booking, "dispute_decided", $"The IQA upheld the {decision}: {(decision == "assessor" ? "the assessor is paid in full" : "the centre is refunded")}. Their decision is final. Reasons: {reasons.Trim()}", "Independent IQA");
        Webhooks.Queue(db, booking, Webhooks.DisputeDecided, new { decision, reasons = reasons.Trim(), fee_paid_by = loser, fee_pence = fee.TotalPence });
        Audit.Add(db, "assessor", reviewer.Name, "dispute.decided", "dispute", d.Id.ToString(), decision);
        await db.SaveChangesAsync(ct);

        await ChargeFeeAsync(tracked, booking, me, fee, loser, ct);
        await bookings.ApplyOutcomeAsync(booking, Outcomes.FromDecision(decision), new Actor("system", "Independent IQA"), ct);

        var line = $"The independent IQA upheld the {decision}. Their decision is final. Their reasons are on the booking. The {loser} pays the IQA's {Money.Format(fee.TotalPence)} fee.";
        await notify.ToCentreAsync(booking, "Peer review decided", line, ct);
        await notify.ToAssessorAsync(booking, "Peer review decided", line, ct);
        await notify.ToAssessorAccountAsync(me.Id, "Thanks for your review", $"<p>Your decision has been sent to both sides. Your {Money.Format(fee.TotalPence)} fee {(tracked.FeeStatus == "charged" ? "is being paid out to you through Stripe" : "couldn't be taken yet; Ecordia is following it up")}.</p>", $"/Assessor/Reviews/{d.Id}", "Open the review", ct);
    }

    private async Task ChargeFeeAsync(Dispute d, Booking b, Assessor reviewer, ReviewFee fee, string loser, CancellationToken ct)
    {
        string? customer, method;
        if (loser == "centre")
        {
            var centre = await db.Centres.AsNoTracking().FirstAsync(c => c.Id == b.CentreId, ct);
            (customer, method) = (centre.StripeCustomerId, centre.PaymentMethodId);
        }
        else
        {
            var assessor = await db.Assessors.AsNoTracking().FirstAsync(a => a.Id == b.AssessorId, ct);
            (customer, method) = (assessor.StripeCustomerId, null);   // the card saved with their listing
        }
        ChargeResult result = customer is null || reviewer.ConnectAccountId is null
            ? new ChargeResult(false, null, customer is null ? $"The {loser} has no card on file." : "The IQA's payouts aren't set up.")
            : await payments.ChargeSavedCardAsync(new SavedCardCharge(d.Id, customer, method, fee.TotalPence, reviewer.ConnectAccountId,
                $"Ecordia Assess peer review fee, booking {b.Reference}"), ct);
        var tracked = await db.Disputes.FirstAsync(x => x.Id == d.Id, ct);
        tracked.FeeStatus = result.Charged ? "charged" : "owed";
        tracked.FeePaymentIntentId = result.PaymentIntentId;
        tracked.FeeProblem = result.Charged ? null : result.Problem;
        await db.SaveChangesAsync(ct);
        if (!result.Charged)
        {
            log.LogWarning("Review fee for {Booking} not taken from the {Loser}: {Problem}", b.Reference, loser, result.Problem);
            await notify.ToEcordiaAsync($"Peer review fee owed ({b.Reference})", $"<p>The {loser} lost the peer review, but the {Money.Format(fee.TotalPence)} fee for the IQA ({EmailHtml.E(reviewer.DisplayName)}) couldn't be taken: {EmailHtml.E(result.Problem)}. Please collect it and pay the IQA.</p>", "/Platform/Disputes", ct);
        }
    }

    /// <summary>The jobs: invitations not answered and reviews not decided in time go to another IQA; disputes with nobody available try again.</summary>
    public async Task ChaseReviewersAsync(CancellationToken ct)
    {
        using var _ = DbScope.Use(DbScope.ForPlatform());
        var now = DateTime.UtcNow;
        var late = await db.DisputeInvites.Where(i => (i.Status == "invited" && i.RespondByUtc < now) || (i.Status == "accepted" && i.DecideByUtc < now)).Take(50).ToListAsync(ct);
        foreach (var i in late)
        {
            var wasAccepted = i.Status == "accepted";
            i.Status = "lapsed";
            if (wasAccepted) await RemoveReviewerAsync(i.DisputeId, "The IQA didn't decide in time.", ct);
            await db.SaveChangesAsync(ct);
            await notify.ToAssessorAccountAsync(i.ReviewerId, "Review passed to another IQA", wasAccepted
                ? "<p>You didn't decide the dispute in time, so it has gone to another IQA. No fee is due to you for it.</p>"
                : "<p>You didn't reply in time, so the dispute has gone to another IQA.</p>", "/Assessor/Reviews", "Your reviews", ct);
            await PickReviewerAsync(await db.Disputes.AsNoTracking().FirstAsync(x => x.Id == i.DisputeId, ct), ct);
        }
        foreach (var d in await db.Disputes.AsNoTracking().Where(x => x.Status == DisputeStatus.NoReviewer).Take(20).ToListAsync(ct))
            await PickReviewerAsync(d, ct);
    }
}
