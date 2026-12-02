namespace EcordiaAssess.Core;

/// <summary>
/// Where a booking is (spec 5, 6 and 11):
/// requested → quoted (or declined / lapsed / withdrawn) → approved (card hold placed) → in_progress →
/// submitted (the centre's review window) → completed (paid), or fix_requested → completed / refunded.
/// A quote change while in progress: change_requested → in_progress. Cancelling: before work starts the hold is
/// released (cancelled); after it starts the assessor claims time and expenses so far (cancel_claim → completed).
/// </summary>
public static class BookingStatus
{
    public const string Requested = "requested";
    public const string Quoted = "quoted";
    public const string Declined = "declined";
    public const string Lapsed = "lapsed";
    public const string Withdrawn = "withdrawn";
    public const string Approved = "approved";
    public const string InProgress = "in_progress";
    public const string ChangeRequested = "change_requested";
    public const string Submitted = "submitted";
    public const string FixRequested = "fix_requested";
    public const string Completed = "completed";
    public const string Refunded = "refunded";
    public const string Cancelled = "cancelled";
    public const string CancelClaim = "cancel_claim";
    /// <summary>The automatic rule has decided (paid in full, or refunded); the losing side can still send it to peer review.</summary>
    public const string OutcomePending = "outcome_pending";
    /// <summary>With an independent IQA for peer review; the hold stays until they decide.</summary>
    public const string Disputed = "disputed";

    public static readonly string[] Open = [Requested, Quoted, Approved, InProgress, ChangeRequested, Submitted, FixRequested, CancelClaim, OutcomePending, Disputed];
    public static readonly string[] Closed = [Declined, Lapsed, Withdrawn, Completed, Refunded, Cancelled];
    /// <summary>The assessor can open the evidence (spec 6: temporary access for the length of the booking).</summary>
    public static readonly string[] EvidenceOpen = [Approved, InProgress, ChangeRequested, FixRequested];
    /// <summary>Money is held on the centre's card.</summary>
    public static readonly string[] Held = [Approved, InProgress, ChangeRequested, Submitted, FixRequested, CancelClaim, OutcomePending, Disputed];

    public static bool IsOpen(string s) => Open.Contains(s);

    public static string Label(string s) => s switch
    {
        Requested => "Waiting for a quote",
        Quoted => "Quote to approve",
        Declined => "Declined",
        Lapsed => "Lapsed (no reply)",
        Withdrawn => "Withdrawn",
        Approved => "Booked",
        InProgress => "In progress",
        ChangeRequested => "Quote change to approve",
        Submitted => "Work submitted",
        FixRequested => "Fix requested",
        Completed => "Paid",
        Refunded => "Refunded",
        Cancelled => "Cancelled",
        CancelClaim => "Cancelled: claim for work so far",
        OutcomePending => "Outcome decided: can go to peer review",
        Disputed => "With an IQA for peer review",
        _ => s,
    };

    /// <summary>The colour family for a status chip.</summary>
    public static string Tone(string s) => s switch
    {
        Quoted or ChangeRequested or Submitted => "action",
        Approved or InProgress => "info",
        Completed => "good",
        FixRequested or CancelClaim or OutcomePending or Disputed => "warn",
        Declined or Lapsed or Withdrawn or Refunded or Cancelled => "muted",
        _ => "neutral",
    };
}

/// <summary>The actions on a booking and who may take them when.</summary>
public static class BookingActions
{
    public static bool AssessorCanQuote(string s) => s == BookingStatus.Requested;
    public static bool AssessorCanDecline(string s) => s is BookingStatus.Requested or BookingStatus.Quoted;
    public static bool AssessorCanStart(string s) => s == BookingStatus.Approved;
    public static bool AssessorCanChangeQuote(string s) => s is BookingStatus.Approved or BookingStatus.InProgress;
    public static bool AssessorCanSubmit(string s) => s is BookingStatus.InProgress or BookingStatus.FixRequested;
    public static bool AssessorCanClaim(string s) => s == BookingStatus.CancelClaim;

    public static bool CentreCanApproveQuote(string s) => s == BookingStatus.Quoted;
    public static bool CentreCanApproveChange(string s) => s == BookingStatus.ChangeRequested;
    public static bool CentreCanWithdraw(string s) => s is BookingStatus.Requested or BookingStatus.Quoted;
    /// <summary>After approval: before work starts the hold is released; after, the assessor claims work so far.</summary>
    public static bool CentreCanCancel(string s) => s is BookingStatus.Approved or BookingStatus.InProgress or BookingStatus.ChangeRequested;
    public static bool CentreCanReview(string s) => s == BookingStatus.Submitted;
    public static bool CentreCanRate(string s) => s is BookingStatus.Completed or BookingStatus.Refunded;
}

/// <summary>
/// Quality grounds a centre may reject work on (spec 11). Disagreeing with the outcome, such as a "not yet competent"
/// decision, is not one of them.
/// </summary>
public static class QueryGrounds
{
    public static readonly (string Key, string Label)[] All =
    [
        ("not_fully_assessed", "Evidence not fully assessed"),
        ("feedback_too_thin", "Feedback too thin to support the decision"),
        ("guidance_not_followed", "The centre's guidance or assessment strategy wasn't followed"),
        ("wrong_criteria", "Assessed against the wrong criteria or standard"),
        ("time_or_receipts", "Time logged or receipts don't match the work"),
    ];

    public static bool IsValid(string key) => All.Any(g => g.Key == key);
    public static string Label(string key) => All.FirstOrDefault(g => g.Key == key).Label ?? key;
}

public static class Decisions
{
    public static readonly (string Key, string Label)[] All =
    [
        ("competent", "Competent / criteria met"),
        ("partial", "Partly met (some criteria still to evidence)"),
        ("not_yet", "Not yet competent"),
        ("referred", "Referred"),
    ];

    public static bool IsValid(string key) => All.Any(d => d.Key == key);
    public static string Label(string key) => All.FirstOrDefault(d => d.Key == key).Label ?? key;
}

/// <summary>The evidence types an assessor may be allowed to add to a learner's portfolio (spec 6).</summary>
public static class EvidenceTypes
{
    public static readonly (string Key, string Label)[] All =
    [
        ("observation", "Observation records"),
        ("witness_statement", "Witness statements"),
        ("professional_discussion", "Professional discussions"),
        ("photo", "Photos"),
        ("question_answer", "Questions and answers"),
    ];

    public static string Describe(bool allowAdding, string addTypes)
    {
        if (!allowAdding) return "View only: the assessor can't add evidence.";
        var keys = addTypes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (keys.Length == 0) return "The assessor can add any kind of evidence.";
        return "The assessor can add: " + string.Join(", ", keys.Select(k => All.FirstOrDefault(t => t.Key == k).Label ?? k).Select(l => l.ToLowerInvariant())) + ".";
    }
}

public static class CentreKinds
{
    public static readonly (string Key, string Label)[] All =
    [
        ("college", "College"),
        ("training_provider", "Independent training provider"),
        ("employer_provider", "Employer-provider"),
        ("school", "School or sixth form"),
        ("university", "University"),
        ("other", "Other centre"),
    ];

    public static string Label(string? key) => All.FirstOrDefault(k => k.Key == key).Label ?? "Centre";
}

public static class ComplianceKinds
{
    public static readonly (string Key, string Label)[] All =
    [
        ("insurance", "Professional indemnity / public liability insurance"),
        ("dbs", "DBS check (needed for site visits and observations)"),
        ("occupational_competence", "Occupational competence"),
        ("cpd", "CPD record"),
    ];

    public static string Label(string key) => All.FirstOrDefault(k => k.Key == key).Label ?? key;
}

public static class QualificationKinds
{
    public static readonly (string Key, string Label)[] All =
    [
        ("cava", "CAVA (Certificate in Assessing Vocational Achievement)"),
        ("taqa", "TAQA assessor unit"),
        ("a1", "A1 / A2"),
        ("d32", "D32 / D33"),
        ("iqa", "IQA (internal quality assurance)"),
        ("other", "Other"),
    ];

    public static string Label(string key) => All.FirstOrDefault(k => k.Key == key).Label ?? key;
}

/// <summary>Short booking references people can read out: "AS-7K3M9Q" style, no 0/O or 1/I.</summary>
public static class References
{
    private const string Chars = "23456789ABCDEFGHJKMNPQRSTUVWXYZ";

    public static string NewBooking()
    {
        Span<char> c = stackalloc char[6];
        for (var i = 0; i < c.Length; i++) c[i] = Chars[System.Security.Cryptography.RandomNumberGenerator.GetInt32(Chars.Length)];
        return "AS-" + new string(c);
    }
}
