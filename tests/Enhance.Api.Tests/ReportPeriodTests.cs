using Enhance.Api.Features.Reports;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// When a report is due, and for which period. These are the rules a manager relies on without reading them, so they
/// are asserted directly rather than through the job: an Egyptian workspace starts its fiscal year in July, and
/// "mid-year" is 31 December for it and 30 June for a workspace that starts in January.
/// </summary>
public sealed class ReportPeriodTests
{
    private const int July = 7;
    private const int January = 1;

    [Fact]
    public void The_first_and_the_sixteenth_close_a_fortnight()
    {
        var first = FiscalCalendar.Due(new DateOnly(2026, 12, 1), July);
        Assert.NotNull(first);
        Assert.Equal(ReportCadence.Fortnight, first!.Cadence);
        Assert.Equal(new DateOnly(2026, 11, 16), first.Start);
        Assert.Equal(new DateOnly(2026, 12, 1), first.End);

        var sixteenth = FiscalCalendar.Due(new DateOnly(2026, 12, 16), July);
        Assert.NotNull(sixteenth);
        Assert.Equal(new DateOnly(2026, 12, 1), sixteenth!.Start);
        Assert.Equal(new DateOnly(2026, 12, 16), sixteenth.End);
        Assert.Equal("1-16 December 2026", sixteenth.Label(July));
    }

    [Fact]
    public void An_ordinary_day_closes_nothing()
    {
        Assert.Null(FiscalCalendar.Due(new DateOnly(2026, 12, 20), July));
        Assert.Null(FiscalCalendar.Due(new DateOnly(2027, 2, 28), July));
    }

    [Fact]
    public void A_fiscal_quarter_closes_at_the_end_of_its_third_month()
    {
        var period = FiscalCalendar.Due(new DateOnly(2026, 9, 30), July);
        Assert.NotNull(period);
        Assert.Equal(ReportCadence.Quarter, period!.Cadence);
        Assert.Equal(new DateOnly(2026, 7, 1), period.Start);
        Assert.Equal(1, period.Quarter(July));
        Assert.Contains("Q1", period.Label(July));

        // 31 December in a July year is the mid-year, not a quarter: the quarter that closes then is inside it.
        var third = FiscalCalendar.Due(new DateOnly(2027, 3, 31), July);
        Assert.NotNull(third);
        Assert.Equal(ReportCadence.Quarter, third!.Cadence);
        Assert.Equal(3, third.Quarter(July));
        Assert.Equal(new DateOnly(2027, 1, 1), third.Start);
    }

    [Fact]
    public void The_longest_period_wins_when_a_day_closes_several()
    {
        // 31 December is a quarter end and, in a July year, the mid-year too.
        Assert.Equal(ReportCadence.MidYear, FiscalCalendar.Due(new DateOnly(2026, 12, 31), July)!.Cadence);
        // 30 June is the quarter end, the mid-year in a January year and the year end in a July year.
        Assert.Equal(ReportCadence.MidYear, FiscalCalendar.Due(new DateOnly(2027, 6, 30), January)!.Cadence);
        Assert.Equal(ReportCadence.YearEnd, FiscalCalendar.Due(new DateOnly(2027, 6, 30), July)!.Cadence);
    }

    [Fact]
    public void The_year_end_covers_the_whole_fiscal_year()
    {
        var period = FiscalCalendar.Due(new DateOnly(2027, 6, 30), July);
        Assert.NotNull(period);
        Assert.Equal(new DateOnly(2026, 7, 1), period!.Start);
        Assert.Equal(new DateOnly(2027, 6, 30), period.End);
        Assert.Equal(365, period.Days);
        Assert.Equal("Year end July 2026-June 2027", period.Label(July));
    }

    [Fact]
    public void A_workspace_that_starts_in_january_gets_its_own_mid_year()
    {
        var period = FiscalCalendar.Due(new DateOnly(2027, 6, 30), January);
        Assert.Equal(ReportCadence.MidYear, period!.Cadence);
        Assert.Equal(new DateOnly(2027, 1, 1), period.Start);
        Assert.Equal(ReportCadence.YearEnd, FiscalCalendar.Due(new DateOnly(2027, 12, 31), January)!.Cadence);
    }

    [Fact]
    public void The_next_and_the_last_due_day_are_both_findable()
    {
        // 31 December closes a quarter and, in a July year, the mid-year: the mid-year wins and is the next one due.
        Assert.Equal(new DateOnly(2026, 12, 31), FiscalCalendar.NextDue(new DateOnly(2026, 12, 20), July));
        Assert.Equal(new DateOnly(2026, 12, 16), FiscalCalendar.LastDue(new DateOnly(2026, 12, 20), July));
    }

    [Fact]
    public void An_unset_or_impossible_start_month_falls_back_to_july()
    {
        Assert.Equal(7, FiscalCalendar.StartMonth(null));
        Assert.Equal(7, FiscalCalendar.StartMonth(0));
        Assert.Equal(7, FiscalCalendar.StartMonth(13));
        Assert.Equal(1, FiscalCalendar.StartMonth(1));
    }

    [Fact]
    public void The_previous_period_is_the_one_that_ended_the_day_before()
    {
        var period = FiscalCalendar.Due(new DateOnly(2026, 12, 16), July)!;
        var previous = PeriodReportBuilder.Previous(period);
        Assert.Equal(new DateOnly(2026, 11, 16), previous.Start);
        Assert.Equal(new DateOnly(2026, 11, 30), previous.End);

        // The 1st closes the second half of the month before, so its own previous period is the first half of it.
        var second = FiscalCalendar.Due(new DateOnly(2026, 12, 1), July)!;
        var before = PeriodReportBuilder.Previous(second);
        Assert.Equal(new DateOnly(2026, 11, 1), before.Start);
        Assert.Equal(new DateOnly(2026, 11, 15), before.End);

        var quarter = FiscalCalendar.Due(new DateOnly(2027, 3, 31), July)!;
        var previousQuarter = PeriodReportBuilder.Previous(quarter);
        Assert.Equal(new DateOnly(2026, 10, 1), previousQuarter.Start);
        Assert.Equal(new DateOnly(2026, 12, 31), previousQuarter.End);
    }
}
