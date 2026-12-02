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
        Assert.False(hasRegulation);   // the practice file has no regulation column, so Ofqual's dates are used
        var five = rows.Single(r => r.Code == "P0000005");
        Assert.Equal("Diploma in Future Care Skills, regulated early (practice)", five.Title);
        Assert.Equal(new DateOnly(2027, 9, 1), five.OperationalStart);
        Assert.Equal("Health and Social Care", five.Sector);
    }

    [Fact]
    public void Ofqual_regulation_dates_match_LARS_aims_by_qualification_number()
    {
        var lars = RegisterSyncService.ParseLars(PracticeFeeds.LarsCsv(), new RegisterFeedOptions.LarsFeed(), out _);
        var ofqual = RegisterSyncService.ParseOfqual(PracticeFeeds.OfqualCsv(), new RegisterFeedOptions.OfqualFeed());
        var rows = RegisterSyncService.WithOfqual(lars, ofqual, addMissing: true);
        Assert.Equal(new DateOnly(2026, 6, 1), rows.Single(r => r.Code == "P0000005").RegulationStart);
        Assert.Equal(lars.Count, rows.Count);   // already in LARS: not added twice
        Assert.Equal("60312345", RegisterSyncService.Qan("603/1234/5"));
    }

    // Laid out as the real files were on 2 Dec 2026 (columns cut down; the parsers find columns by name).
    private const string RealLars = "\"LearnAimRef\",\"EffectiveFrom\",\"LearnAimRefTitle\",\"NotionalNVQLevelv2\",\"OperationalStartDate\",\"AwardOrgCode\",\"RgltnStartDate\",\"SectorSubjectAreaTier2\"\n"
        + "\"61073313\",\"2026-09-01\",\"Award in ESOL Skills for Life (Reading)\",\"1\",\"2026-12-08\",\"OCNLR\",\"2026-08-20\",\"14.1\"\n"
        + "\"50012345\",\"2012-08-01\",\"An older aim, no operational date\",\"2\",\"\",\"CG\",\"\",\"1.3\"\n";
    private const string RealOfqual = "﻿Qualification Number,Qualification Title,Owner Organisation Recognition Number,Owner Organisation Name,Owner Organisation Acronym,Qualification Level,Qualification SSA,Qualification Status,Regulation Start Date,Operational Start Date,Offered In England\n"
        + "610/7339/8,OCN NI Level 3 Diploma in Health and Social Care Practice (Northern Ireland),RN5327,Open College Network Northern Ireland,OCN NI,Level 3,01.3 Health and social care,Available to learners,2026-04-08 16:10:08,2026-04-01 22:59:59,No\n"
        + "610/7331/3,Award in ESOL Skills for Life (Reading),RN1,OCN London,OCNLR,Entry Level,14.1 Foundations for learning and life,Available to learners,2026-08-20 09:00:00,2026-12-08 00:00:00,Yes\n";

    [Fact]
    public void Real_LARS_layout_uses_its_operational_and_regulation_dates_falling_back_to_effective_from()
    {
        var rows = RegisterSyncService.ParseLars(RealLars, new RegisterFeedOptions.LarsFeed(), out var hasRegulation);
        Assert.True(hasRegulation);
        var esol = rows.Single(r => r.Code == "61073313");
        Assert.Equal((new DateOnly(2026, 12, 8), new DateOnly(2026, 8, 20)), (esol.OperationalStart, esol.RegulationStart));
        Assert.Equal(new DateOnly(2012, 8, 1), rows.Single(r => r.Code == "50012345").OperationalStart);
    }

    [Fact]
    public void Qualifications_only_Ofqual_lists_such_as_Northern_Irelands_are_added_under_their_number()
    {
        var lars = RegisterSyncService.ParseLars(RealLars, new RegisterFeedOptions.LarsFeed(), out _);
        var ofqual = RegisterSyncService.ParseOfqual(RealOfqual, new RegisterFeedOptions.OfqualFeed());
        var rows = RegisterSyncService.WithOfqual(lars, ofqual, addMissing: true);
        var ni = rows.Single(r => r.Code == "61073398");
        Assert.Equal("OCN NI Level 3 Diploma in Health and Social Care Practice (Northern Ireland)", ni.Title);
        Assert.Equal(("3", "OCN NI", "610/7339/8", "Available to learners"), (ni.Level, ni.AwardingBody, ni.QualificationNumber, ni.Status));
        Assert.Equal((new DateOnly(2026, 4, 8), new DateOnly(2026, 4, 1)), (ni.RegulationStart, ni.OperationalStart));
        Assert.Equal("E", ofqual.Single(r => r.Code == "61073313").Level);
        Assert.Equal(3, rows.Count);   // 61073313 is in LARS already; 610/7331/3 = 61073313, so only the NI one is added
        Assert.Equal(2, RegisterSyncService.WithOfqual(lars, ofqual, addMissing: false).Count);
    }

    [Fact]
    public void The_LARS_download_page_link_to_the_newest_learning_aims_file_is_found()
    {
        const string page = """
            <a href="/find-a-learning-aim/DownloadData/GetDownloadFileAsync?fileName=published%2F011%2FLearningDelivery_V011_CSV.Zip">old</a>
            <a href="/find-a-learning-aim/DownloadData/GetDownloadFileAsync?fileName=published%2F012%2FLearningDelivery_V012_MDB.Zip">access</a>
            <a href="/find-a-learning-aim/DownloadData/GetDownloadFileAsync?fileName=published%2F012%2FLearningDelivery_V012_CSV.Zip">new</a>
            """;
        Assert.Equal("/find-a-learning-aim/DownloadData/GetDownloadFileAsync?fileName=published%2F012%2FLearningDelivery_V012_CSV.Zip",
            RegisterSyncService.NewestLink(page, new RegisterFeedOptions.LarsFeed().LinkPattern));
    }

    [Theory]
    [InlineData("2026-06-01")]
    [InlineData("01/06/2026")]
    [InlineData("2026-06-01T00:00:00")]
    public void Feed_dates_are_read_in_the_usual_forms(string text) => Assert.Equal(new DateOnly(2026, 6, 1), RegisterSyncService.Date(text));
}
