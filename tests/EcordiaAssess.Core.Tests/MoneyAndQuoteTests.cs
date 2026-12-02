using EcordiaAssess.Core;

namespace EcordiaAssess.Core.Tests;

public class MoneyAndQuoteTests
{
    [Theory]
    [InlineData(10000, 1000)]   // 10% of £100 is £10
    [InlineData(3000, 500)]     // 10% of £30 is £3, so the £5 minimum
    [InlineData(5000, 500)]     // exactly the minimum
    [InlineData(0, 0)]          // nothing to charge on
    public void Booking_fee_is_the_percentage_or_the_minimum_whichever_is_higher(int work, int fee) =>
        Assert.Equal(fee, FeeSettings.Default.FeeFor(work));

    [Fact]
    public void Quote_totals_add_assessor_VAT_and_the_fee_with_its_own_VAT()
    {
        var lines = new List<QuoteLineInput>
        {
            new(LineKinds.Hourly, "Assessment time", 4, 3500),     // £140
            new(LineKinds.Mileage, "Mileage", 60, 45),              // £27
            new(LineKinds.Expense, "Parking", 1, 800),              // £8
        };
        var t = QuoteMaths.Totals(lines, Money.VatRate, FeeSettings.Default);
        Assert.Equal(17500, t.SubtotalPence);
        Assert.Equal(3500, t.VatPence);
        Assert.Equal(21000, t.TotalPence);
        Assert.Equal(1750, t.FeePence);        // 10% of the work before VAT
        Assert.Equal(350, t.FeeVatPence);
        Assert.Equal(23100, t.HoldPence);      // quoted total plus Ecordia's fee and its VAT
    }

    [Fact]
    public void An_assessor_not_VAT_registered_adds_no_VAT_but_the_fee_still_has_VAT()
    {
        var t = QuoteMaths.Totals([new QuoteLineInput(LineKinds.PerAssessment, "Assessments", 2, 6000)], 0m, FeeSettings.Default);
        Assert.Equal(0, t.VatPence);
        Assert.Equal(12000, t.TotalPence);
        Assert.Equal(1200, t.FeePence);
        Assert.Equal(240, t.FeeVatPence);
        Assert.Equal(13440, t.HoldPence);
    }

    [Fact]
    public void A_quote_needs_an_assessment_fee_line_and_sensible_numbers()
    {
        Assert.NotNull(QuoteMaths.Problem([]));
        Assert.NotNull(QuoteMaths.Problem([new QuoteLineInput(LineKinds.Mileage, "Mileage", 10, 45)]));
        Assert.NotNull(QuoteMaths.Problem([new QuoteLineInput(LineKinds.Hourly, "Time", 0, 3500)]));
        Assert.NotNull(QuoteMaths.Problem([new QuoteLineInput("bribe", "?", 1, 100)]));
        Assert.Null(QuoteMaths.Problem([new QuoteLineInput(LineKinds.Hourly, "Time", 2, 3500)]));
    }

    [Fact]
    public void Settlement_never_takes_more_than_quoted_per_line_and_never_more_than_the_hold()
    {
        var hourly = Guid.NewGuid();
        var lines = new List<ClaimLine> { new(hourly, LineKinds.Hourly, 4, 3500, 6, false) };   // claimed 6 of a 4-hour cap
        var hold = QuoteMaths.Totals([new QuoteLineInput(LineKinds.Hourly, "Time", 4, 3500)], 0m, FeeSettings.Default).HoldPence;
        var s = Settle.Work(lines, 0m, FeeSettings.Default, hold);
        Assert.Equal(4m, s.Lines[hourly].Quantity);
        Assert.Equal(14000, s.WorkPence);
        Assert.True(s.CapturePence <= hold);
    }

    [Fact]
    public void Hourly_work_is_charged_for_the_actual_hours_up_to_the_cap()
    {
        var hourly = Guid.NewGuid();
        var s = Settle.Work([new ClaimLine(hourly, LineKinds.Hourly, 4, 3500, 2.5m, false)], 0m, FeeSettings.Default, 100000);
        Assert.Equal(8750, s.WorkPence);
        Assert.Equal(875 + 175, s.FeePence);   // fee worked out again on the actual work, with VAT
        Assert.Equal(8750 + 1050, s.CapturePence);
    }

    [Fact]
    public void Expenses_without_a_receipt_are_not_paid()
    {
        var parking = Guid.NewGuid();
        var time = Guid.NewGuid();
        var s = Settle.Work([new ClaimLine(time, LineKinds.Hourly, 2, 3000, 2, false), new ClaimLine(parking, LineKinds.Expense, 1, 800, 1, false)], 0m, FeeSettings.Default, 100000);
        Assert.Equal(0, s.Lines[parking].Pence);
        var withReceipt = Settle.Work([new ClaimLine(time, LineKinds.Hourly, 2, 3000, 2, false), new ClaimLine(parking, LineKinds.Expense, 1, 800, 1, true)], 0m, FeeSettings.Default, 100000);
        Assert.Equal(800, withReceipt.Lines[parking].Pence);
    }

    [Fact]
    public void Mileage_is_a_fixed_rate_so_needs_no_receipt()
    {
        var miles = Guid.NewGuid();
        var s = Settle.Work([new ClaimLine(miles, LineKinds.Mileage, 60, 45, 50, false)], 0m, FeeSettings.Default, 100000);
        Assert.Equal(2250, s.Lines[miles].Pence);
    }

    [Fact]
    public void A_minimum_fee_never_pushes_the_charge_over_the_hold()
    {
        var t = Guid.NewGuid();
        // Hold for £10 of work with a £5 minimum fee; claiming everything must still fit.
        var hold = QuoteMaths.Totals([new QuoteLineInput(LineKinds.PerAssessment, "x", 1, 1000)], 0m, FeeSettings.Default).HoldPence;
        var s = Settle.Work([new ClaimLine(t, LineKinds.PerAssessment, 1, 1000, 1, false)], 0m, FeeSettings.Default, hold);
        Assert.Equal(hold, s.CapturePence);
        Assert.Equal(1000, s.WorkPence);
    }

    [Theory]
    [InlineData("35", 3500)]
    [InlineData("£1,200.50", 120050)]
    [InlineData("0.45", 45)]
    [InlineData("abc", null)]
    [InlineData("-3", null)]
    public void Money_parses_pounds_typed_in_forms(string text, int? pence) => Assert.Equal(pence, Money.Parse(text));

    [Fact]
    public void Money_formats_whole_pounds_without_pence() =>
        Assert.Equal(("£12", "£12.50", "£1,234"), (Money.Format(1200), Money.Format(1250), Money.Format(123400)));
}
