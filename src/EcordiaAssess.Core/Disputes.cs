namespace EcordiaAssess.Core;

/// <summary>
/// Disputes and peer review by an independent IQA (spec 11). The automatic rules apply first; the side the automatic
/// outcome went against may send it to peer review within the dispute window; the IQA's decision is final; the losing
/// side pays the IQA's fixed fee.
/// </summary>
public static class Outcomes
{
    /// <summary>The fix was made in time: the assessor is paid in full.</summary>
    public const string Pay = "pay";
    /// <summary>The fix wasn't made in time: the centre is refunded (the hold released).</summary>
    public const string Refund = "refund";

    public static string Label(string outcome) => outcome == Pay ? "The assessor is paid in full" : "The centre is refunded";

    /// <summary>Who may send the automatic outcome to peer review: the side it went against.</summary>
    public static string DisputedBy(string outcome) => outcome == Pay ? "centre" : "assessor";

    /// <summary>What an IQA's decision means for the money: upholding the assessor pays them in full.</summary>
    public static string FromDecision(string decision) => decision == "assessor" ? Pay : Refund;

    /// <summary>The side that pays the IQA's fee: whoever the IQA didn't uphold.</summary>
    public static string Loser(string decision) => decision == "assessor" ? "centre" : "assessor";
}

public static class DisputeStatus
{
    public const string FindingReviewer = "finding_reviewer";
    public const string WithReviewer = "with_reviewer";
    public const string NoReviewer = "no_reviewer";
    public const string Decided = "decided";

    public static string Label(string s) => s switch
    {
        FindingReviewer => "Finding an IQA",
        WithReviewer => "With the IQA",
        NoReviewer => "No IQA available yet",
        Decided => "Decided",
        _ => s,
    };
}

/// <summary>An IQA who could review a dispute.</summary>
/// <param name="AssessesSkill">They assess the booking's standard or learning aim (preferred).</param>
/// <param name="SameSector">They assess something in the same sector subject area (the wider match, preferred next).</param>
public sealed record ReviewerCandidate(Guid AssessorId, bool AssessesSkill, bool SameSector = false);

public static class ReviewerPick
{
    /// <summary>
    /// Picks one at random: from those who assess the booking's standard or aim if there are any, then from those in
    /// the same sector subject area (LARS), otherwise from everyone eligible. Who is eligible (independent, verified, IQA, opted in) is decided before this.
    /// </summary>
    public static Guid? Choose(IReadOnlyList<ReviewerCandidate> candidates, Func<int, int>? random = null)
    {
        if (candidates.Count == 0) return null;
        var matching = candidates.Where(c => c.AssessesSkill).ToList();
        var sector = candidates.Where(c => c.SameSector).ToList();
        var pool = matching.Count > 0 ? matching : sector.Count > 0 ? sector : candidates.ToList();
        var next = random ?? System.Security.Cryptography.RandomNumberGenerator.GetInt32;
        return pool[next(pool.Count)].AssessorId;
    }
}

public sealed record ReviewFee(int BeforeVatPence, int VatPence)
{
    public int TotalPence => BeforeVatPence + VatPence;

    public static ReviewFee For(int feePence, decimal reviewerVatRate) => new(feePence, Money.VatOn(feePence, reviewerVatRate));
}
