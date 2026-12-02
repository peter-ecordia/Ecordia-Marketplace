using EcordiaAssess.Core;
using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace EcordiaAssess.Portal.Pages.Centre.Bookings;

/// <summary>
/// One booking, from the centre's side. Approving and paying (and quote changes and cancelling, which move money) are
/// for the centre's admins; bookers request, add guidance, review the work and rate.
/// </summary>
public sealed class CentreBookingModel(AssessDb db, BookingService bookings, MessagingService messaging, DisputeService disputes, IncentiveService incentives) : CentrePage(db)
{
    public BookingView View { get; private set; } = null!;
    public Booking B => View.Booking;
    /// <summary>The booking's own message thread (section 11.2), and its unread messages for this side.</summary>
    public Guid? ThreadId { get; private set; }
    public int ThreadUnread { get; private set; }

    private async Task LoadThreadAsync(CancellationToken ct)
    {
        if (!CanMessage) return;
        ThreadId = await messaging.BookingThreadIdAsync(B, ct);
        ThreadUnread = await messaging.UnreadInAsync(Session.Actor, ThreadId.Value, ct);
    }
    public bool PaymentCancelled { get; private set; }
    /// <summary>Free bookings left, not counting this one (launch incentives, spec 4).</summary>
    public int FreeBookingsLeft { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid id, string? payment, CancellationToken ct)
    {
        var view = await BookingView.LoadAsync(Db, id, ct);
        if (view is null) return NotFound();
        View = view;
        await LoadThreadAsync(ct);
        PaymentCancelled = payment == "cancelled";
        FreeBookingsLeft = (await incentives.FreeBookingsAsync(Centre.Id, id, ct)).Left;
        return Page();
    }

    private IActionResult Back(string message, Guid id) => Done(message, null, null, null, new { id });

    public Task<IActionResult> OnPostApproveAsync(Guid id, CancellationToken ct) => Try(async () =>
    {
        if (AdminOnly() is { } no) return no;
        var r = await bookings.ApproveQuoteAsync(Session.Actor, id, Session.Email, ct);
        return r.Done ? Back(r.Message, id) : Redirect(r.CheckoutUrl!);
    }, new { id });

    /// <summary>Back from the card page: read the hold back from Stripe straight away (the webhook does the same).</summary>
    public async Task<IActionResult> OnGetPaidAsync(Guid id, string session, CancellationToken ct)
    {
        var ok = await bookings.ConfirmHoldCheckoutAsync(session, ct);
        return ok ? Back("Paid: the money is held on your card (a hold, not a charge). The assessor has been told.", id)
                  : Failed("We haven't heard from the card payment yet. Refresh this page in a minute.", new { id });
    }

    public Task<IActionResult> OnPostRefuseChangeAsync(Guid id, string? reason, CancellationToken ct) => Try(async () =>
    {
        if (AdminOnly() is { } no) return no;
        await bookings.RefuseChangeAsync(Session.Actor, id, reason, ct);
        return Back("Quote change not approved. The approved quote stands.", id);
    }, new { id });

    public Task<IActionResult> OnPostWithdrawAsync(Guid id, CancellationToken ct) => Try(async () =>
    {
        await bookings.WithdrawAsync(Session.Actor, id, ct);
        return Back("Request withdrawn. Nothing was charged.", id);
    }, new { id });

    public Task<IActionResult> OnPostCancelAsync(Guid id, string? reason, CancellationToken ct) => Try(async () =>
    {
        if (AdminOnly() is { } no) return no;
        await bookings.CancelAsync(Session.Actor, id, reason, ct);
        var b = await bookings.LoadAsync(id, Session.Actor, ct);
        return Back(b.Status == BookingStatus.Cancelled ? "Cancelled. The hold on your card is released in full."
            : "Cancelled. The assessor will claim for the time and expenses so far; you'll be able to review the claim.", id);
    }, new { id });

    public Task<IActionResult> OnPostApproveWorkAsync(Guid id, CancellationToken ct) => Try(async () =>
    {
        await bookings.ApproveWorkAsync(Session.Actor, id, ct);
        return Back("Approved. Your card has been charged for the work done and the rest of the hold released.", id);
    }, new { id });

    public string? PostedGround { get; private set; }
    public string? PostedDetail { get; private set; }

    public Task<IActionResult> OnPostQueryAsync(Guid id, string? ground, string? detail, CancellationToken ct)
    {
        (PostedGround, PostedDetail) = (ground, detail);
        return TryKeep(async () =>
        {
            await bookings.QueryAsync(Session.Actor, id, ground ?? "", detail ?? "", ct);
            return Back("Fix requested. The assessor has their one chance to put it right; nothing is charged meanwhile.", id);
        }, async () => { View = (await BookingView.LoadAsync(Db, id, ct))!; await LoadThreadAsync(ct); });
    }

    public Task<IActionResult> OnPostGuidanceAsync(Guid id, string kind, string? title, IFormFile? file, CancellationToken ct) => Try(async () =>
    {
        var upload = ToUpload(file) ?? throw ApiProblem.Invalid("Choose the file to add.");
        await bookings.AttachDocumentAsync(Session.Actor, id, kind, title ?? upload.FileName, upload, ct);
        return Back("Guidance added. The assessor confirms they've read it before they start.", id);
    }, new { id });

    public Task<IActionResult> OnPostRateAsync(Guid id, int stars, string? comment, CancellationToken ct) => Try(async () =>
    {
        await bookings.RateAsync(Session.Actor, id, stars, comment, ct);
        return Back("Thanks: your rating helps other centres.", id);
    }, new { id });

    /// <summary>A link, not a form: the evidence lives on another site, and a form may only go to this one (Content-Security-Policy form-action).</summary>
    public Task<IActionResult> OnGetEvidenceAsync(Guid id, Guid evidenceId, CancellationToken ct) => Try(async () =>
    {
        var url = await bookings.OpenEvidenceAsync(Session.Actor, id, evidenceId, Ip, ct);
        return url is null ? Failed("This evidence has no link.", new { id }) : Redirect(url);
    }, new { id });


    /// <summary>Peer review (spec 11): what was typed is kept if there's a problem.</summary>
    public string? PostedStatement { get; private set; }

    public Task<IActionResult> OnPostAcceptOutcomeAsync(Guid id, CancellationToken ct) => Try(async () =>
    {
        if (AdminOnly() is { } no) return no;
        await bookings.AcceptOutcomeAsync(Session.Actor, id, ct);
        return Done("Outcome accepted.", null, null, null, new { id });
    }, new { id });

    public Task<IActionResult> OnPostDisputeAsync(Guid id, string? statement, CancellationToken ct)
    {
        PostedStatement = statement;
        return TryKeep(async () =>
        {
        if (AdminOnly() is { } no) return no;
            await disputes.RaiseAsync(Session.Actor, id, statement, ct);
            return Done("Sent to peer review. An independent IQA is being picked at random; the hold stays until they decide.", null, null, null, new { id });
        }, async () => { View = (await BookingView.LoadAsync(Db, id, ct))!; await LoadThreadAsync(ct); });
    }

    public Task<IActionResult> OnPostStatementAsync(Guid id, string? statement, CancellationToken ct)
    {
        PostedStatement = statement;
        return TryKeep(async () =>
        {
            await disputes.AddStatementAsync(Session.Actor, id, statement, ct);
            return Done("Statement added for the IQA.", null, null, null, new { id });
        }, async () => { View = (await BookingView.LoadAsync(Db, id, ct))!; await LoadThreadAsync(ct); });
    }

    /// <summary>Why a button isn't showing ("Can't find a button?").</summary>
    public IEnumerable<string> ButtonHelp()
    {
        var s = B.Status;
        if (!IsAdmin && (BookingActions.CentreCanApproveQuote(s) || BookingActions.CentreCanApproveChange(s) || BookingActions.CentreCanCancel(s)))
            yield return "Approve and pay, quote changes and Cancel: only your centre's admins can do these, because they move money. Ask an admin (Team shows who they are).";
        if (!BookingActions.CentreCanApproveQuote(s)) yield return "Approve and pay: only when a quote is waiting" + (s == BookingStatus.Requested ? "; the assessor hasn't quoted yet." : ".");
        if (!BookingActions.CentreCanReview(s)) yield return "Approve work and Ask for a fix: only while submitted work is in its review window.";
        if (BookingActions.CentreCanReview(s) && View.Query is not null) yield return "Ask for a fix: the assessor has already had their one chance to put this right.";
        if (!BookingActions.CentreCanWithdraw(s) && !BookingActions.CentreCanCancel(s)) yield return "Withdraw or Cancel: not possible once the work is submitted or the booking has closed.";
        if (!BookingActions.CentreCanRate(s)) yield return "Rate the assessor: once the booking is paid or closed.";
        if (s != BookingStatus.OutcomePending || B.PendingOutcome != Outcomes.Pay) yield return "Send to peer review: only when the automatic outcome goes against you (the fix was made in time) and before it goes through.";
        else if (!IsAdmin) yield return "Send to peer review and Accept the outcome: only your centre's admins can, because they move money.";
        yield return "Download evidence: evidence can be viewed in the learner's portfolio but never downloaded here.";
    }
}
