using EcordiaAssess.Core;

namespace EcordiaAssess.Core.Tests;

public class DisputeRuleTests
{
    [Fact]
    public void Only_the_side_the_outcome_went_against_can_dispute_it()
    {
        Assert.Equal("centre", Outcomes.DisputedBy(Outcomes.Pay));       // fix made in time: the centre may disagree
        Assert.Equal("assessor", Outcomes.DisputedBy(Outcomes.Refund));  // fix not made: the assessor may disagree
    }

    [Fact]
    public void The_IQA_decision_sets_the_money_and_the_side_not_upheld_pays_the_fee()
    {
        Assert.Equal(Outcomes.Pay, Outcomes.FromDecision("assessor"));
        Assert.Equal(Outcomes.Refund, Outcomes.FromDecision("centre"));
        Assert.Equal("centre", Outcomes.Loser("assessor"));
        Assert.Equal("assessor", Outcomes.Loser("centre"));
    }

    [Fact]
    public void An_IQA_who_assesses_the_same_standard_is_preferred()
    {
        var match = Guid.NewGuid();
        var others = Enumerable.Range(0, 5).Select(_ => new ReviewerCandidate(Guid.NewGuid(), false)).ToList();
        for (var i = 0; i < 20; i++)
            Assert.Equal(match, ReviewerPick.Choose([.. others, new ReviewerCandidate(match, true)]));
    }

    [Fact]
    public void Without_a_match_anyone_eligible_can_be_picked_at_random()
    {
        var candidates = Enumerable.Range(0, 4).Select(_ => new ReviewerCandidate(Guid.NewGuid(), false)).ToList();
        Assert.Equal(candidates[2].AssessorId, ReviewerPick.Choose(candidates, _ => 2));
        var seen = Enumerable.Range(0, 200).Select(_ => ReviewerPick.Choose(candidates)).Distinct().Count();
        Assert.True(seen > 1, "the pick should vary");
    }

    [Fact]
    public void No_eligible_IQA_means_nobody_is_picked() => Assert.Null(ReviewerPick.Choose([]));

    [Fact]
    public void The_review_fee_adds_VAT_only_for_a_VAT_registered_IQA()
    {
        Assert.Equal(2500, ReviewFee.For(2500, 0m).TotalPence);
        Assert.Equal((2500, 500, 3000), (ReviewFee.For(2500, Money.VatRate).BeforeVatPence, ReviewFee.For(2500, Money.VatRate).VatPence, ReviewFee.For(2500, Money.VatRate).TotalPence));
    }

    [Fact]
    public void A_booking_waiting_on_peer_review_keeps_its_hold_and_stays_open()
    {
        Assert.Contains(BookingStatus.OutcomePending, BookingStatus.Held);
        Assert.Contains(BookingStatus.Disputed, BookingStatus.Held);
        Assert.True(BookingStatus.IsOpen(BookingStatus.Disputed));
        Assert.DoesNotContain(BookingStatus.Disputed, BookingStatus.EvidenceOpen);   // the assessor's access ended at submission
        Assert.False(BookingActions.CentreCanCancel(BookingStatus.Disputed));
    }
}
