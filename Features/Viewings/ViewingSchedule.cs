namespace Enhance.Api.Features.Viewings;

/// <summary>
/// The working hours a customer may book inside. The grid, the time zone, the notice period and how far
/// ahead bookings open all come from configuration, so the endpoint and the UI cannot drift apart.
/// </summary>
public sealed class ViewingSchedule
{
    private readonly TimeZoneInfo _zone;
    private readonly HashSet<DayOfWeek> _workingDays;

    public ViewingSchedule(IConfiguration config)
    {
        var section = config.GetSection("Viewings");
        TimeZoneId = section.GetValue("TimeZone", "Africa/Cairo") ?? "Africa/Cairo";
        _zone = ResolveZone(TimeZoneId);
        OpenHour = section.GetValue("OpenHour", 9);
        CloseHour = section.GetValue("CloseHour", 19);
        SlotMinutes = Math.Max(15, section.GetValue("SlotMinutes", 60));
        DaysAhead = Math.Clamp(section.GetValue("DaysAhead", 14), 1, 60);
        LeadTimeHours = Math.Max(0, section.GetValue("LeadTimeHours", 2));

        var days = section.GetSection("WorkingDays").Get<string[]>()
                   ?? ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];
        _workingDays = [.. days.Select(ParseDay).Where(d => d is not null).Select(d => d!.Value)];
    }

    public string TimeZoneId { get; }

    /// <summary>The workspace's own clock. Anything that groups by the day a person reads asks this, so the grid,
    /// the slot list and the team calendar cannot disagree about where a day starts.</summary>
    public TimeZoneInfo Zone => _zone;
    public int OpenHour { get; }
    public int CloseHour { get; }
    public int SlotMinutes { get; }
    public int DaysAhead { get; }
    public int LeadTimeHours { get; }

    /// <summary>The earliest start a customer may pick: now plus the notice period.</summary>
    public DateTimeOffset Earliest => DateTimeOffset.UtcNow.AddHours(LeadTimeHours);

    public DateTimeOffset LocalNow => TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, _zone);

    public DateTimeOffset ToLocal(DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, _zone);

    public DateOnly FirstDay => DateOnly.FromDateTime(LocalNow.DateTime);

    public IEnumerable<DateOnly> Days(int daysAhead)
    {
        var first = FirstDay;
        for (var i = 0; i < daysAhead; i++) yield return first.AddDays(i);
    }

    public IEnumerable<DateTimeOffset> SlotsFor(DateOnly day)
    {
        if (!_workingDays.Contains(day.DayOfWeek)) yield break;
        for (var minutes = OpenHour * 60; minutes + SlotMinutes <= CloseHour * 60; minutes += SlotMinutes)
        {
            var local = day.ToDateTime(new TimeOnly(minutes / 60, minutes % 60));
            if (TryToUtc(local, out var utc)) yield return utc;
        }
    }

    /// <summary>True only for a start that sits exactly on the grid: right day, right hour, no stray minutes.</summary>
    public bool IsSlotStart(DateTimeOffset start)
    {
        var local = ToLocal(start);
        if (local.Second != 0 || local.Millisecond != 0) return false;
        var day = DateOnly.FromDateTime(local.DateTime);
        return SlotsFor(day).Any(slot => slot.UtcTicks == start.UtcTicks);
    }

    public DateTimeOffset DayStartUtc(DateOnly day)
        => TryToUtc(day.ToDateTime(TimeOnly.MinValue), out var utc) ? utc : new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

    public DateTimeOffset DayEndUtc(DateOnly day) => DayStartUtc(day.AddDays(1));

    public string Label(DateTimeOffset start) => ToLocal(start).ToString("ddd d MMM HH:mm");

    private bool TryToUtc(DateTime local, out DateTimeOffset utc)
    {
        utc = default;
        if (_zone.IsInvalidTime(local)) return false;
        try
        {
            utc = new DateTimeOffset(local, _zone.GetUtcOffset(local)).ToUniversalTime();
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static DayOfWeek? ParseDay(string value) =>
        Enum.TryParse<DayOfWeek>(value, true, out var day) ? day : null;

    private static TimeZoneInfo ResolveZone(string id)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.Utc; }
        catch (InvalidTimeZoneException) { return TimeZoneInfo.Utc; }
    }
}
