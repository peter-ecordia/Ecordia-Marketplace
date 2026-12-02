using EcordiaAssess.Core;
using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace EcordiaAssess.Portal.Pages.Assessor.Jobs;

/// <summary>One booking, from the assessor's side: quote or decline, start, open evidence, change the quote, submit, fix, claim, rate.</summary>
public sealed class JobModel(AssessDb db, BookingService bookings, MessagingService messaging, DisputeService disputes) : AssessorPage(db)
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

    public sealed class LineInput
    {
        public string Kind { get; set; } = LineKinds.Hourly;
        public string? Label { get; set; }
        public string? Quantity { get; set; }
        public string? Rate { get; set; }
    }

    public sealed class ClaimInputModel
    {
        public Guid LineId { get; set; }
        public string? Quantity { get; set; }
        public IFormFile? Receipt { get; set; }
    }

    /// <summary>Quote rows, filled from the assessor's rates the first time.</summary>
    public List<LineInput> Lines { get; private set; } = [];

    /// <summary>What was typed, kept when a problem re-draws the page (so nothing has to be typed again).</summary>
    public string? PostedNote { get; private set; }
    public string? PostedReason { get; private set; }
    public string? PostedDecision { get; private set; }
    public string? PostedFeedback { get; private set; }
    public Dictionary<Guid, string?> PostedClaims { get; private set; } = [];

    private Func<Task> Reload(Guid id, List<LineInput>? lines = null) => async () =>
    {
        View = (await BookingView.LoadAsync(Db, id, default))!;
        await LoadThreadAsync(default);
        Lines = lines is { Count: > 0 } ? [.. lines, .. Enumerable.Range(0, Math.Max(0, 8 - lines.Count)).Select(_ => new LineInput { Kind = LineKinds.Expense })] : DefaultLines();
    };

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        var view = await BookingView.LoadAsync(Db, id, ct);
        if (view is null) return NotFound();
        View = view;
        await LoadThreadAsync(ct);
        Lines = DefaultLines();
        return Page();
    }

    private List<LineInput> DefaultLines()
    {
        var a = Assessor;
        var rows = new List<LineInput>();
        if (View.Approved is { } q)
            rows.AddRange(q.Lines.OrderBy(l => l.SortOrder).Select(l => new LineInput { Kind = l.Kind, Label = l.Label, Quantity = l.Quantity.ToString("0.##"), Rate = (l.UnitPence / 100m).ToString("0.00") }));
        else
        {
            if (a.HourlyPence is { } h) rows.Add(new LineInput { Kind = LineKinds.Hourly, Label = "Assessment time (cap)", Quantity = Math.Max(1, B.LearnerCount).ToString(), Rate = (h / 100m).ToString("0.00") });
            if (a.PerAssessmentPence is { } p) rows.Add(new LineInput { Kind = LineKinds.PerAssessment, Label = "Assessments", Quantity = B.LearnerCount.ToString(), Rate = (p / 100m).ToString("0.00") });
            if (B.Mode == "in_person")
            {
                if (a.HalfDayPence is { } hd) rows.Add(new LineInput { Kind = LineKinds.HalfDay, Label = "Observation half-day", Quantity = "1", Rate = (hd / 100m).ToString("0.00") });
                if (a.MileagePence is { } m) rows.Add(new LineInput { Kind = LineKinds.Mileage, Label = "Mileage (return)", Quantity = "", Rate = (m / 100m).ToString("0.00") });
                if (a.TravelHourPence is { } t) rows.Add(new LineInput { Kind = LineKinds.TravelTime, Label = "Travel time", Quantity = "", Rate = (t / 100m).ToString("0.00") });
                rows.Add(new LineInput { Kind = LineKinds.Expense, Label = "Parking or fares (receipt)", Quantity = "1", Rate = "" });
            }
        }
        while (rows.Count < 8) rows.Add(new LineInput { Kind = LineKinds.Expense });
        return rows;
    }

    private static List<QuoteLineInput> Parse(List<LineInput> rows)
    {
        var list = new List<QuoteLineInput>();
        foreach (var r in rows)
        {
            if (string.IsNullOrWhiteSpace(r.Quantity) && string.IsNullOrWhiteSpace(r.Rate)) continue;
            if (!decimal.TryParse(r.Quantity, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var qty))
                throw ApiProblem.Invalid($"\"{r.Label ?? LineKinds.Label(r.Kind)}\": enter a quantity.");
            var rate = Money.Parse(r.Rate) ?? throw ApiProblem.Invalid($"\"{r.Label ?? LineKinds.Label(r.Kind)}\": enter a rate in pounds.");
            list.Add(new QuoteLineInput(r.Kind, string.IsNullOrWhiteSpace(r.Label) ? LineKinds.Label(r.Kind) : r.Label.Trim(), qty, rate));
        }
        return list;
    }

    private IActionResult Back(string message) => Done(message, null, null, null, new { id = RouteData.Values["id"] });

    public Task<IActionResult> OnPostQuoteAsync(Guid id, List<LineInput> lines, string? note, CancellationToken ct)
    {
        PostedNote = note;
        return TryKeep(async () =>
        {
            var q = await bookings.QuoteAsync(Session.Actor, id, Parse(lines), note, ct);
            return Back($"Quote sent: {Money.Format(q.TotalPence)} for your work. The centre has been told.");
        }, Reload(id, lines));
    }

    public Task<IActionResult> OnPostDeclineAsync(Guid id, string? reason, CancellationToken ct) => Try(async () =>
    {
        await bookings.DeclineAsync(Session.Actor, id, reason, ct);
        return Back("Declined. The centre has been told.");
    }, new { id });

    public Task<IActionResult> OnPostStartAsync(Guid id, bool guidanceRead, CancellationToken ct) => Try(async () =>
    {
        await bookings.StartAsync(Session.Actor, id, guidanceRead, ct);
        return Back("Started. Open the evidence below.");
    }, new { id });

    public Task<IActionResult> OnPostChangeAsync(Guid id, List<LineInput> lines, string reason, CancellationToken ct)
    {
        PostedReason = reason;
        return TryKeep(async () =>
        {
            var q = await bookings.RequestChangeAsync(Session.Actor, id, Parse(lines), reason, ct);
            return Back($"Quote change sent to the centre: {Money.Format(q.TotalPence)}. Carry on within the approved quote until they approve it.");
        }, Reload(id, lines));
    }

    /// <summary>A link, not a form: the evidence lives on another site, and a form may only go to this one (Content-Security-Policy form-action).</summary>
    public Task<IActionResult> OnGetEvidenceAsync(Guid id, Guid evidenceId, CancellationToken ct) => Try(async () =>
    {
        var url = await bookings.OpenEvidenceAsync(Session.Actor, id, evidenceId, Ip, ct);
        return url is null ? Failed("This evidence has no link yet. Ask the centre.", new { id }) : Redirect(url);
    }, new { id });

    public Task<IActionResult> OnPostSubmitAsync(Guid id, string? decision, string? feedback, List<ClaimInputModel> claims, CancellationToken ct)
    {
        (PostedDecision, PostedFeedback) = (decision, feedback);
        PostedClaims = claims.ToDictionary(c => c.LineId, c => c.Quantity);
        return TryKeep(async () =>
    {
        var list = claims.Select(c => new ClaimInput(c.LineId,
            decimal.TryParse(c.Quantity, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var q) ? q : 0,
            ToUpload(c.Receipt))).ToList();
        await bookings.SubmitAsync(Session.Actor, id, new SubmitInput(decision, feedback, list), ct);
        var b = await bookings.LoadAsync(id, Session.Actor, ct);
        return Back(b.Status == BookingStatus.OutcomePending ? $"Fix submitted in time, so you're paid in full on {b.DisputeWindowEndsUtc?.ToLocalTime():dddd d MMMM}, unless the centre sends it to peer review first."
            : "Submitted. The centre has its review window; then the charge is approved automatically.");
    }, Reload(id));
    }

    public Task<IActionResult> OnPostRateAsync(Guid id, int stars, string? comment, CancellationToken ct) => Try(async () =>
    {
        await bookings.RateAsync(Session.Actor, id, stars, comment, ct);
        return Back("Thanks for rating the centre.");
    }, new { id });


    /// <summary>Peer review (spec 11): what was typed is kept if there's a problem.</summary>
    public string? PostedStatement { get; private set; }

    public Task<IActionResult> OnPostAcceptOutcomeAsync(Guid id, CancellationToken ct) => Try(async () =>
    {
        await bookings.AcceptOutcomeAsync(Session.Actor, id, ct);
        return Done("Outcome accepted.", null, null, null, new { id });
    }, new { id });

    public Task<IActionResult> OnPostDisputeAsync(Guid id, string? statement, CancellationToken ct)
    {
        PostedStatement = statement;
        return TryKeep(async () =>
        {
            await disputes.RaiseAsync(Session.Actor, id, statement, ct);
            return Done("Sent to peer review. An independent IQA is being picked at random; the hold stays until they decide.", null, null, null, new { id });
        }, Reload(id));
    }

    public Task<IActionResult> OnPostStatementAsync(Guid id, string? statement, CancellationToken ct)
    {
        PostedStatement = statement;
        return TryKeep(async () =>
        {
            await disputes.AddStatementAsync(Session.Actor, id, statement, ct);
            return Done("Statement added for the IQA.", null, null, null, new { id });
        }, Reload(id));
    }

    /// <summary>Why a button isn't showing ("Can't find a button?").</summary>
    public IEnumerable<string> ButtonHelp()
    {
        var s = B.Status;
        if (!BookingActions.AssessorCanQuote(s)) yield return "Send quote: only while the request is waiting for your reply" + (s == BookingStatus.Requested ? "." : $" (this one is {BookingStatus.Label(s).ToLowerInvariant()}).");
        if (s == BookingStatus.Requested && !Assessor.PayoutsReady) yield return "Send quote: set up payouts first (Payouts), so you can be paid.";
        if (!BookingStatus.EvidenceOpen.Contains(s)) yield return "Open evidence: the evidence opens when the centre approves your quote and closes when you submit or the booking ends.";
        if (!BookingActions.AssessorCanChangeQuote(s)) yield return "Ask for a quote change: only once booked and before you submit; if one is already waiting, the centre has to decide it first.";
        if (!BookingActions.AssessorCanSubmit(s) && s != BookingStatus.CancelClaim) yield return "Submit: after you press Start, or when the centre asks for a fix.";
        if (!BookingActions.CentreCanRate(s)) yield return "Rate the centre: once the booking is paid or closed.";
        if (s != BookingStatus.OutcomePending || B.PendingOutcome != Outcomes.Refund) yield return "Send to peer review: only when the automatic outcome goes against you (a fix not made in time) and before it goes through.";
        yield return "Cancel: only the centre can cancel a booking. If you can't do it, decline before you quote, or speak to the centre.";
    }
}
