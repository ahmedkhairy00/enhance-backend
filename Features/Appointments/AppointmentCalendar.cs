using Enhance.Api.Domain;
using Enhance.Api.Features.Viewings;

namespace Enhance.Api.Features.Appointments;

/// <summary>
/// The calendar arithmetic, with no database and no HTTP in it: which days a request covers, and which day each
/// appointment belongs to on the workspace's clock. It is separate so the answers can be tested directly rather
/// than through a booking that has to race the clock to exist.
/// </summary>
public static class AppointmentCalendar
{
    /// <summary>The longest range one request may ask for, so a screen cannot pull a year of history in one call.</summary>
    public const int MaxDays = 62;

    /// <summary>The day a person reads, for an instant stored in UTC.</summary>
    public static DateOnly LocalDate(DateTimeOffset instant, TimeZoneInfo zone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, zone).DateTime);

    /// <summary>
    /// The days a request covers. With neither end named it is the month around <paramref name="today"/>, which is
    /// what a calendar screen opens on. With only a start it is that whole month. Null means the request is out of
    /// bounds and the caller should be told so rather than handed a quietly shortened range.
    /// </summary>
    public static (DateOnly First, int Days)? Window(DateOnly? from, DateOnly? to, DateOnly today)
    {
        var first = from ?? new DateOnly(today.Year, today.Month, 1);
        var last = to ?? new DateOnly(first.Year, first.Month, DateTime.DaysInMonth(first.Year, first.Month));

        if (last < first) return null;
        var days = last.DayNumber - first.DayNumber + 1;
        if (days > MaxDays) return null;
        return (first, days);
    }

    /// <summary>
    /// Every day in the window, in order, with that day's appointments on it. A day with nothing on it is still a
    /// row: the grid draws a box for it, and a missing row would read as a day that does not exist.
    /// </summary>
    public static IReadOnlyList<AppointmentDayDto> Group(IReadOnlyList<Viewing> viewings, DateOnly first,
        int days, TimeZoneInfo zone)
    {
        var buckets = new Dictionary<DateOnly, List<Viewing>>();
        foreach (var viewing in viewings)
        {
            var day = LocalDate(viewing.StartsAt, zone);
            if (!buckets.TryGetValue(day, out var list))
            {
                list = new List<Viewing>();
                buckets[day] = list;
            }
            list.Add(viewing);
        }

        var result = new List<AppointmentDayDto>(days);
        for (var offset = 0; offset < days; offset++)
        {
            var day = first.AddDays(offset);
            var items = buckets.TryGetValue(day, out var found)
                ? found.OrderBy(v => v.StartsAt).ToList()
                : new List<Viewing>();
            result.Add(new AppointmentDayDto(day.ToString("yyyy-MM-dd"), items.Select(v => v.ToDto()).ToList()));
        }
        return result;
    }
}
