namespace Enhance.Api.Features.Reports;

/// <summary>How often a workspace is sent its numbers.</summary>
public enum ReportCadence
{
    /// <summary>Twice a month: the 1st covers the 1st to the 15th, the 16th covers the 16th to the end.</summary>
    Fortnight = 0,

    /// <summary>The end of every third fiscal month.</summary>
    Quarter = 1,

    /// <summary>The end of the sixth fiscal month.</summary>
    MidYear = 2,

    /// <summary>The end of the twelfth fiscal month.</summary>
    YearEnd = 3
}

/// <summary>One closed period, inclusive at both ends, with the words a report puts on it.</summary>
public sealed record ReportPeriod(ReportCadence Cadence, DateOnly Start, DateOnly End)
{
    public string Key => $"{Cadence}:{End:yyyy-MM-dd}";

    public int Days => End.DayNumber - Start.DayNumber + 1;

    /// <summary>How the period is named in a subject line and at the top of the email.</summary>
    public string Label(int startMonth) => Cadence switch
    {
        ReportCadence.Fortnight => $"{Start.Day}-{End.Day} {End:MMMM yyyy}",
        ReportCadence.Quarter => $"Q{Quarter(startMonth)} {FiscalYearLabel(Start, startMonth)} ({Start:MMM}-{End:MMM yyyy})",
        ReportCadence.MidYear => $"Mid-year {Start:MMMM yyyy}-{End:MMMM yyyy}",
        _ => $"Year end {Start:MMMM yyyy}-{End:MMMM yyyy}"
    };

    public int Quarter(int startMonth) => (FiscalCalendar.FiscalMonth(Start, startMonth) - 1) / 3 + 1;

    public static string FiscalYearLabel(DateOnly fiscalStart, int startMonth)
    {
        var start = new DateOnly(fiscalStart.Year, startMonth, 1);
        if (fiscalStart < start) start = start.AddYears(-1);
        return $"{start.Year}/{(start.Year + 1) % 100:00}";
    }
}

/// <summary>
/// When a report is due, and for which period.
///
/// A fiscal year is a start month the workspace chooses, because "mid-year" and "year end" mean nothing without one.
/// An Egyptian company starts in July, which is why that is the default: the fiscal year runs 1 July to 30 June.
///
/// A day can carry more than one period (30 June is a quarter end, the mid-year and the year end at once). One email
/// goes out and the longest period wins, because three emails on one morning is noise, and the shorter periods are
/// already inside the longer one.
/// </summary>
public static class FiscalCalendar
{
    public const int DefaultStartMonth = 7;

    public static int StartMonth(int? stored) => stored is >= 1 and <= 12 ? stored.Value : DefaultStartMonth;

    /// <summary>Which fiscal month a date falls in, counting the workspace's start month as 1.</summary>
    public static int FiscalMonth(DateOnly day, int startMonth)
    {
        var month = StartMonth(startMonth);
        return ((day.Month - month) % 12 + 12) % 12 + 1;
    }

    public static DateOnly MonthEnd(DateOnly day) => new(day.Year, day.Month, DateTime.DaysInMonth(day.Year, day.Month));

    public static (DateOnly Start, DateOnly End) FiscalYear(DateOnly day, int startMonth)
    {
        var month = StartMonth(startMonth);
        var thisYear = new DateOnly(day.Year, month, 1);
        var start = day >= thisYear ? thisYear : thisYear.AddYears(-1);
        return (start, MonthEnd(start.AddMonths(11)));
    }

    /// <summary>The period that closes on this day, if any.</summary>
    public static ReportPeriod? Due(DateOnly day, int startMonth)
    {
        var month = StartMonth(startMonth);
        var (yearStart, _) = FiscalYear(day, month);
        var fiscalMonth = FiscalMonth(day, month);
        var monthEnd = day.Day == DateTime.DaysInMonth(day.Year, day.Month);

        if (monthEnd && fiscalMonth == 12) return new(ReportCadence.YearEnd, yearStart, day);
        if (monthEnd && fiscalMonth == 6) return new(ReportCadence.MidYear, yearStart, day);
        if (monthEnd && fiscalMonth % 3 == 0) return new(ReportCadence.Quarter, yearStart.AddMonths(fiscalMonth - 3), day);

        // The fortnight ends the day before the next one starts. The 16th closes the 1st to the 15th, and the 1st
        // closes the 16th to the last day of the month before it - fifteen days each, and no day in two reports. This
        // used to run to the closing day itself, so the 1st and the 16th each appeared in two consecutive reports and
        // the boundary days were counted twice, which is the one kind of wrong a reader of a report cannot check.
        if (day.Day == 1)
        {
            var previous = day.AddMonths(-1);
            var lastDay = new DateOnly(previous.Year, previous.Month, DateTime.DaysInMonth(previous.Year, previous.Month));
            return new(ReportCadence.Fortnight, new DateOnly(previous.Year, previous.Month, 16), lastDay);
        }

        if (day.Day == 16)
        {
            var first = new DateOnly(day.Year, day.Month, 1);
            return new(ReportCadence.Fortnight, first, first.AddDays(14));
        }

        return null;
    }

    /// <summary>The first day after <paramref name="day"/> on which a report is due.</summary>
    public static DateOnly? NextDue(DateOnly day, int startMonth)
    {
        for (var offset = 1; offset <= 400; offset++)
        {
            var candidate = day.AddDays(offset);
            if (Due(candidate, startMonth) is not null) return candidate;
        }
        return null;
    }

    /// <summary>The most recent day on or before <paramref name="day"/> on which a report was due.</summary>
    public static DateOnly? LastDue(DateOnly day, int startMonth)
    {
        for (var offset = 0; offset <= 400; offset++)
        {
            var candidate = day.AddDays(-offset);
            if (Due(candidate, startMonth) is not null) return candidate;
        }
        return null;
    }
}
