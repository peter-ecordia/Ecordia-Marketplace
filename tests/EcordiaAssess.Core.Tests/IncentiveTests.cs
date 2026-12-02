using EcordiaAssess.Core;
using EcordiaAssess.Data;

namespace EcordiaAssess.Core.Tests;

public class IncentiveTests
{
    private static readonly DateTime Now = new(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Yearly_cap_resets_at_the_renewal_which_free_months_move_back()
    {
        // Spec 3.2: yearly plan, 2 months per referral, cap 3. Three referrals in year one give 6 free months, so it
        // renews in month 18; the next 3 count from that renewal.
        var subscribed = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Assert.Equal(subscribed, Incentives.TermStart("year", null, subscribed, subscribed, Now));
        var renewal = subscribed.AddMonths(18);
        Assert.Equal(renewal, Incentives.TermStart("year", renewal, subscribed, subscribed, renewal.AddDays(5)));
        Assert.True(Incentives.WithinCap(2, 3));
        Assert.False(Incentives.WithinCap(3, 3));
        var paidTo = subscribed.AddYears(1);
        for (var i = 0; i < 3; i++) paidTo = Incentives.Extend(paidTo, 2);
        Assert.Equal(subscribed.AddMonths(18), paidTo);
    }

    [Fact]
    public void Monthly_cap_resets_every_12_months_from_the_first_payment()
    {
        var first = new DateTime(2025, 3, 10, 0, 0, 0, DateTimeKind.Utc);
        Assert.Equal(new DateTime(2026, 3, 10, 0, 0, 0, DateTimeKind.Utc), Incentives.TermStart("month", null, first, first, Now));
    }

    [Fact]
    public void A_cap_of_0_means_no_rewards() => Assert.False(Incentives.WithinCap(0, 0));

    [Fact]
    public void Free_bookings_run_out_by_number_or_date()
    {
        var until = Now.AddDays(30);
        Assert.Equal(3, Incentives.FreeBookingsLeft(3, until, 0, Now));
        Assert.Equal(1, Incentives.FreeBookingsLeft(3, until, 2, Now));
        Assert.Equal(0, Incentives.FreeBookingsLeft(3, until, 5, Now));
        Assert.Equal(0, Incentives.FreeBookingsLeft(3, Now.AddDays(-1), 0, Now));
        Assert.Equal(0, Incentives.FreeBookingsLeft(0, until, 0, Now));   // switched off
    }

    [Fact]
    public void Free_bookings_last_from_launch_or_from_joining_later()
    {
        var launch = new DateOnly(2027, 1, 4);
        var early = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        Assert.Equal(new DateTime(2027, 4, 4, 0, 0, 0, DateTimeKind.Utc), Incentives.FreeBookingsUntil(launch, early, 90));
        var late = new DateTime(2027, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        Assert.Equal(late.AddDays(90), Incentives.FreeBookingsUntil(launch, late, 90));   // a centre connecting later from another e-portfolio
        Assert.Equal(early.AddDays(90), Incentives.FreeBookingsUntil(null, early, 90));
    }

    [Theory]
    [InlineData("07700 900123", "07700900123")]
    [InlineData("+44 7700 900123", "07700900123")]
    [InlineData("0113 496 0000", null)]
    [InlineData("", null)]
    public void Mobiles_are_matched_in_one_form(string typed, string? expected) => Assert.Equal(expected, Incentives.NormaliseMobile(typed));

    [Fact]
    public void Which_register_entries_can_be_chosen()
    {
        var today = new DateOnly(2026, 12, 2);
        Assert.True(RegisterRules.Selectable("standard", null, null, today));                                // every standard, even closed ones
        Assert.True(RegisterRules.Selectable("aim", new DateOnly(2026, 6, 1), new DateOnly(2027, 9, 1), today));  // regulated before it operates
        Assert.False(RegisterRules.Selectable("aim", new DateOnly(2027, 1, 1), new DateOnly(2026, 1, 1), today)); // regulation not started
        Assert.True(RegisterRules.Selectable("aim", null, new DateOnly(2020, 9, 1), today));
        Assert.False(RegisterRules.Selectable("aim", null, new DateOnly(2027, 9, 1), today));
        Assert.False(RegisterRules.Selectable("aim", null, null, today));
    }

    [Fact]
    public void An_IQA_in_the_same_sector_is_preferred_when_nobody_assesses_the_same_standard()
    {
        var sector = Guid.NewGuid();
        var others = Enumerable.Range(0, 5).Select(_ => new ReviewerCandidate(Guid.NewGuid(), false)).ToList();
        for (var i = 0; i < 20; i++) Assert.Equal(sector, ReviewerPick.Choose([.. others, new ReviewerCandidate(sector, false, true)]));
    }

    [Fact]
    public void The_standards_feed_keeps_the_latest_version_of_each_standard()
    {
        var rows = RegisterSyncService.ParseStandards(PracticeFeeds.StandardsJson(), new RegisterFeedOptions.StandardsFeed());
        Assert.Equal(8, rows.Count);
        var pr3 = rows.Single(r => r.Code == "PR0003");
        Assert.Equal(("1.2", "Approved for delivery", "3"), (pr3.Version, pr3.Status, pr3.Level));
        Assert.Contains(rows, r => r.Code == "PR0008" && r.Status == "Withdrawn");   // closed standards still come in
    }

    [Fact]
    public void The_LARS_file_gives_titles_with_commas_dates_and_sectors()
    {
        var rows = RegisterSyncService.ParseLars(PracticeFeeds.LarsCsv(), new RegisterFeedOptions.LarsFeed(), out var hasRegulation);
        Assert.False(hasRegulation);   // so the Ofqual feed is used
        var five = rows.Single(r => r.Code == "P0000005");
        Assert.Equal("Diploma in Future Care Skills, regulated early (practice)", five.Title);
        Assert.Equal(new DateOnly(2027, 9, 1), five.OperationalStart);
        Assert.Equal("Health and Social Care", five.Sector);
    }

    [Fact]
    public void Ofqual_regulation_dates_match_LARS_aims_by_qualification_number()
    {
        var dates = RegisterSyncService.ParseOfqual(PracticeFeeds.OfqualCsv(), new RegisterFeedOptions.OfqualFeed());
        Assert.Equal(new DateOnly(2026, 6, 1), dates[RegisterSyncService.Qan("P0000005")]);
        Assert.Equal("60312345", RegisterSyncService.Qan("603/1234/5"));
    }

    [Theory]
    [InlineData("2026-06-01")]
    [InlineData("01/06/2026")]
    [InlineData("2026-06-01T00:00:00")]
    public void Feed_dates_are_read_in_the_usual_forms(string text) => Assert.Equal(new DateOnly(2026, 6, 1), RegisterSyncService.Date(text));
}
