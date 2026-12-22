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
    public void The_first_and_the_sixteenth_close_a_fortnight_of_fifteen_days()
    {
        // The 16th closes the 1st to the 15th. It used to run to the 16th itself, which made a sixteen-day report and
        // put the 16th in two consecutive ones.
        var sixteenth = FiscalCalendar.Due(new DateOnly(2026, 12, 16), July);
        Assert.NotNull(sixteenth);
        Assert.Equal(ReportCadence.Fortnight, sixteenth!.Cadence);
        Assert.Equal(new DateOnly(2026, 12, 1), sixteenth.Start);
        Assert.Equal(new DateOnly(2026, 12, 15), sixteenth.End);
        Assert.Equal("1-15 December 2026", sixteenth.Label(July));

        // The 1st closes the 16th to the last day of the month before it - never to itself.
        var first = FiscalCalendar.Due(new DateOnly(2027, 1, 1), July);
        Assert.NotNull(first);
        Assert.Equal(ReportCadence.Fortnight, first!.Cadence);
        Assert.Equal(new DateOnly(2026, 12, 16), first.Start);
        Assert.Equal(new DateOnly(2026, 12, 31), first.End);
        Assert.Equal("16-31 December 2026", first.Label(July));
    }

    [Fact]
    public void The_four_boundary_days_leave_no_day_in_two_reports()
    {
        var july = July;
        // The 15th closes nothing: the 16th's report already covers it.
        Assert.Null(FiscalCalendar.Due(new DateOnly(2026, 12, 15), july));

        // The 16th covers the 1st to the 15th; the 1st covers the 16th to the end of the month before.
        var sixteenth = FiscalCalendar.Due(new DateOnly(2026, 12, 16), july)!;
        var firstOfNext = FiscalCalendar.Due(new DateOnly(2027, 1, 1), july)!;
        Assert.Equal(new DateOnly(2026, 12, 15), sixteenth.End);
        Assert.Equal(new DateOnly(2026, 12, 16), firstOfNext.Start);
        Assert.True(sixteenth.End < firstOfNext.Start, "one period must end before the next one starts");

        // The last day of the month is a quarter, half or year close, never a fortnight - and in February the
        // fortnight that ends on the 28th is the one the 1st of March closes.
        Assert.Equal(ReportCadence.Quarter, FiscalCalendar.Due(new DateOnly(2026, 9, 30), july)!.Cadence);
        var marchFirst = FiscalCalendar.Due(new DateOnly(2027, 3, 1), july)!;
        Assert.Equal(new DateOnly(2027, 2, 16), marchFirst.Start);
        Assert.Equal(new DateOnly(2027, 2, 28), marchFirst.End);
        Assert.Equal("16-28 February 2027", marchFirst.Label(july));

        // Every period in a year is fifteen days or the tail of a month, and no day appears twice.
        var seen = new Dictionary<DateOnly, int>();
        for (var day = new DateOnly(2026, 1, 1); day < new DateOnly(2027, 1, 1); day = day.AddDays(1))
        {
            var period = FiscalCalendar.Due(day, july);
            if (period is null || period.Cadence != ReportCadence.Fortnight) continue;
            // The first half of a month is always fifteen days. The second runs from the 16th to the month's own end,
            // which is fifteen in a thirty-day month and sixteen in a thirty-one-day one - the tail of a month cannot
            // be made uniform without leaving a day out or putting one in two reports.
            if (period.Start.Day == 1)
                Assert.Equal(15, period.End.DayNumber - period.Start.DayNumber + 1);
            else
            {
                Assert.Equal(16, period.Start.Day);
                Assert.Equal(DateTime.DaysInMonth(period.End.Year, period.End.Month), period.End.Day);
            }
            for (var d = period.Start; d <= period.End; d = d.AddDays(1))
            {
                seen[d] = seen.TryGetValue(d, out var count) ? count + 1 : 1;
            }
        }
        var twice = seen.Where(kv => kv.Value > 1).Select(kv => kv.Key.ToString("yyyy-MM-dd")).ToList();
        Assert.True(twice.Count == 0, "these days are in two fortnightly reports: " + string.Join(", ", twice));
        // And the whole year is covered: every day of it is in exactly one fortnightly report.
        Assert.Equal(365, seen.Count);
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
