using Enhance.Api.Domain;
using Enhance.Api.Features.Appointments;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The calendar arithmetic on its own: which days a request covers and which day an appointment lands on. These run
/// without a database or a request, because the answers that matter here are about midnight and time zones, and a
/// booking that has to race the clock is a poor way to ask them.
/// </summary>
public sealed class AppointmentCalendarTests
{
    private static readonly TimeZoneInfo Cairo = TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo");

    private static Viewing At(DateTimeOffset startsAt) => new()
    {
        StartsAt = startsAt,
        DurationMinutes = 60,
        Name = "Visitor",
        Email = "visitor@example.com"
    };

    [Fact]
    public void An_appointment_after_midnight_local_belongs_to_the_next_day()
    {
        // 22:30Z and 00:30Z are three hours apart in Cairo, and they fall on different days of the week a person
        // reads: the second one is already the 15th there.
        var evening = At(new DateTimeOffset(2026, 12, 14, 20, 30, 0, TimeSpan.Zero));
        var afterMidnight = At(new DateTimeOffset(2026, 12, 14, 22, 30, 0, TimeSpan.Zero));

        var days = AppointmentCalendar.Group([evening, afterMidnight], new DateOnly(2026, 12, 14), 3, Cairo);

        Assert.Equal(3, days.Count);
        Assert.Equal("2026-12-14", days[0].Date);
        Assert.Single(days[0].Appointments);
        Assert.Equal("2026-12-15", days[1].Date);
        Assert.Single(days[1].Appointments);
        Assert.Equal("2026-12-16", days[2].Date);
        Assert.Empty(days[2].Appointments);
    }

    [Fact]
    public void Every_day_in_the_window_is_sent_even_when_nothing_is_on_it()
    {
        var days = AppointmentCalendar.Group([], new DateOnly(2026, 12, 1), 31, Cairo);

        Assert.Equal(31, days.Count);
        Assert.All(days, day => Assert.Empty(day.Appointments));
        Assert.Equal("2026-12-01", days[0].Date);
        Assert.Equal("2026-12-31", days[^1].Date);
    }

    [Fact]
    public void The_days_of_one_day_are_in_the_order_they_happen()
    {
        var afternoon = At(new DateTimeOffset(2026, 12, 14, 13, 0, 0, TimeSpan.Zero));
        var morning = At(new DateTimeOffset(2026, 12, 14, 8, 0, 0, TimeSpan.Zero));

        var days = AppointmentCalendar.Group([afternoon, morning], new DateOnly(2026, 12, 14), 1, Cairo);

        Assert.Equal(morning.Id, days[0].Appointments[0].Id);
        Assert.Equal(afternoon.Id, days[0].Appointments[1].Id);
    }

    [Fact]
    public void The_day_a_clock_changes_is_still_one_day()
    {
        // London moves to summer time at 01:00 on 29 March 2026. 23:30Z on the 28th is 23:30 local that night; 23:30Z
        // on the 29th is half past midnight on the 30th, because the clocks went forward in between.
        var london = TimeZoneInfo.FindSystemTimeZoneById("Europe/London");
        var saturdayNight = At(new DateTimeOffset(2026, 3, 28, 23, 30, 0, TimeSpan.Zero));
        var sundayNight = At(new DateTimeOffset(2026, 3, 29, 23, 30, 0, TimeSpan.Zero));

        Assert.Equal(new DateOnly(2026, 3, 28), AppointmentCalendar.LocalDate(saturdayNight.StartsAt, london));
        Assert.Equal(new DateOnly(2026, 3, 30), AppointmentCalendar.LocalDate(sundayNight.StartsAt, london));
    }

    [Fact]
    public void A_request_with_no_dates_opens_on_the_current_month()
    {
        var window = AppointmentCalendar.Window(null, null, new DateOnly(2026, 2, 17));

        Assert.NotNull(window);
        Assert.Equal(new DateOnly(2026, 2, 1), window!.Value.First);
        Assert.Equal(28, window.Value.Days);
    }

    [Fact]
    public void A_start_on_its_own_covers_that_whole_month()
    {
        var window = AppointmentCalendar.Window(new DateOnly(2026, 4, 9), null, new DateOnly(2026, 12, 1));

        Assert.NotNull(window);
        Assert.Equal(new DateOnly(2026, 4, 9), window!.Value.First);
        Assert.Equal(22, window.Value.Days);
    }

    [Fact]
    public void A_named_range_is_answered_as_named()
    {
        var window = AppointmentCalendar.Window(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 7),
            new DateOnly(2026, 12, 20));

        Assert.NotNull(window);
        Assert.Equal(new DateOnly(2026, 12, 1), window!.Value.First);
        Assert.Equal(7, window.Value.Days);
    }

    [Fact]
    public void A_range_that_ends_before_it_starts_is_refused()
    {
        Assert.Null(AppointmentCalendar.Window(new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 1),
            new DateOnly(2026, 12, 20)));
    }

    [Fact]
    public void A_range_longer_than_the_limit_is_refused_rather_than_shortened()
    {
        var first = new DateOnly(2026, 1, 1);
        var tooLong = first.AddDays(AppointmentCalendar.MaxDays);

        Assert.Null(AppointmentCalendar.Window(first, tooLong, first));
        Assert.NotNull(AppointmentCalendar.Window(first, first.AddDays(AppointmentCalendar.MaxDays - 1), first));
    }
}
