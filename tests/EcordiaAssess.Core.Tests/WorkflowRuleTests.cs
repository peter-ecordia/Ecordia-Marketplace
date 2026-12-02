using EcordiaAssess.Core;

namespace EcordiaAssess.Core.Tests;

public class WorkflowRuleTests
{
    private static readonly TimeZoneInfo London = TimeZoneInfo.FindSystemTimeZoneById("Europe/London");

    private static DateTime Uk(int y, int m, int d, int h) => TimeZoneInfo.ConvertTimeToUtc(new DateTime(y, m, d, h, 0, 0), London);

    [Fact]
    public void Three_working_days_from_a_Thursday_lands_on_Tuesday()
    {
        var thursday = Uk(2026, 12, 3, 10);
        var due = TimeZoneInfo.ConvertTimeFromUtc(WorkingDays.AddUtc(thursday, 3), London);
        Assert.Equal(new DateTime(2026, 12, 8, 10, 0, 0), due);
    }

    [Fact]
    public void Working_days_from_a_Saturday_start_counting_on_Monday()
    {
        var saturday = Uk(2026, 12, 5, 15);
        var due = TimeZoneInfo.ConvertTimeFromUtc(WorkingDays.AddUtc(saturday, 1), London);
        Assert.Equal(DayOfWeek.Tuesday, due.DayOfWeek);
    }

    [Fact]
    public void Evidence_opens_only_while_the_booking_is_running()
    {
        Assert.DoesNotContain(BookingStatus.Requested, BookingStatus.EvidenceOpen);
        Assert.DoesNotContain(BookingStatus.Quoted, BookingStatus.EvidenceOpen);
        Assert.Contains(BookingStatus.Approved, BookingStatus.EvidenceOpen);
        Assert.Contains(BookingStatus.InProgress, BookingStatus.EvidenceOpen);
        Assert.Contains(BookingStatus.FixRequested, BookingStatus.EvidenceOpen);
        Assert.DoesNotContain(BookingStatus.Submitted, BookingStatus.EvidenceOpen);
        Assert.DoesNotContain(BookingStatus.Completed, BookingStatus.EvidenceOpen);
        Assert.DoesNotContain(BookingStatus.Cancelled, BookingStatus.EvidenceOpen);
    }

    [Fact]
    public void Who_can_do_what_and_when()
    {
        Assert.True(BookingActions.AssessorCanQuote(BookingStatus.Requested));
        Assert.False(BookingActions.AssessorCanQuote(BookingStatus.Quoted));
        Assert.True(BookingActions.CentreCanApproveQuote(BookingStatus.Quoted));
        Assert.True(BookingActions.CentreCanWithdraw(BookingStatus.Quoted));
        Assert.False(BookingActions.CentreCanWithdraw(BookingStatus.Approved));
        Assert.True(BookingActions.CentreCanCancel(BookingStatus.InProgress));
        Assert.False(BookingActions.CentreCanCancel(BookingStatus.Submitted));
        Assert.True(BookingActions.CentreCanReview(BookingStatus.Submitted));
        Assert.True(BookingActions.AssessorCanSubmit(BookingStatus.FixRequested));
        Assert.False(BookingActions.CentreCanRate(BookingStatus.InProgress));
        Assert.True(BookingActions.CentreCanRate(BookingStatus.Completed));
    }

    [Fact]
    public void Every_status_is_either_open_or_closed_and_has_a_label()
    {
        foreach (var s in BookingStatus.Open.Concat(BookingStatus.Closed))
        {
            Assert.NotEqual(s, BookingStatus.Label(s));
            Assert.False(BookingStatus.Open.Contains(s) && BookingStatus.Closed.Contains(s));
        }
    }

    [Fact]
    public void Disagreeing_with_the_outcome_is_not_a_quality_ground()
    {
        Assert.False(QueryGrounds.IsValid("disagree_with_decision"));
        Assert.False(QueryGrounds.IsValid("not_yet_competent"));
        Assert.True(QueryGrounds.IsValid("feedback_too_thin"));
    }

    [Fact]
    public void Searchable_only_when_listed_and_paid_or_arranged()
    {
        var now = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);
        Assert.True(Searchable.Is(AssessorStatus.Listed, now.AddDays(10), null, now));
        Assert.True(Searchable.Is(AssessorStatus.Listed, null, new DateOnly(2027, 1, 1), now));
        Assert.False(Searchable.Is(AssessorStatus.Listed, now.AddDays(-1), null, now));
        Assert.False(Searchable.Is(AssessorStatus.Paused, now.AddDays(10), null, now));
        Assert.False(Searchable.Is(AssessorStatus.Suspended, now.AddDays(10), null, now));
        Assert.False(Searchable.Is(AssessorStatus.Unpaid, null, null, now));
    }

    [Fact]
    public void Verification_describes_who_verified_first_and_how_many_since()
    {
        var v = new VerificationView(true, "college", new DateTime(2026, 11, 1), 3, false);
        Assert.Equal("Verified", v.Badge);
        Assert.Contains("a college on 1 November 2026", v.Describe());
        Assert.Contains("2 more centres", v.Describe());
        Assert.Equal("an employer-provider", new VerificationView(true, "employer_provider", DateTime.UtcNow, 1, false).Describe().Split(" on ")[0]["First verified by ".Length..]);
        Assert.Equal("Badge suspended", new VerificationView(true, "college", DateTime.UtcNow, 1, true).Badge);
        Assert.Equal("Unverified", new VerificationView(false, null, null, 0, false).Badge);
    }

    [Fact]
    public void Listing_charge_shows_the_code_then_VAT_at_20_percent()
    {
        var c = ListingCharge.For(25000, new DiscountTerms(20m, null, "once", null));
        Assert.Equal((25000, 5000, 20000, 4000, 24000), (c.PricePence, c.OffPence, c.BeforeVatPence, c.VatPence, c.TotalPence));
        var amount = ListingCharge.For(2500, new DiscountTerms(null, 5000, "forever", null));
        Assert.Equal(0, amount.TotalPence);   // never below zero
        Assert.Equal("20% off for the first 2 years", new DiscountTerms(20m, null, "repeating", 2).Describe());
    }

    [Fact]
    public void Compliance_documents_expire_and_warn_30_days_ahead()
    {
        var today = new DateOnly(2026, 12, 2);
        Assert.Equal(Compliance.State.Expired, Compliance.StateOf(today.AddDays(-1), today));
        Assert.Equal(Compliance.State.ExpiringSoon, Compliance.StateOf(today.AddDays(20), today));
        Assert.Equal(Compliance.State.Current, Compliance.StateOf(today.AddDays(60), today));
    }

    [Fact]
    public void Booking_references_are_readable()
    {
        var r = References.NewBooking();
        Assert.Matches("^AS-[2-9A-HJ-NP-Z]{6}$", r);
    }
}
