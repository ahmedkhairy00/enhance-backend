using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Enhance.Api.Features.Viewings;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Appointments;

/// <summary>
/// The rules a booking has to satisfy, in one place, so the public form, the back office and a reschedule cannot
/// disagree about what an acceptable appointment is. Nothing here decides who may book for whom; that is
/// <see cref="AppointmentScope"/>, and the endpoints ask both.
/// </summary>
public static class AppointmentBooking
{
    /// <summary>The customer details, checked the way the public booking form checks them.</summary>
    public static FieldErrors Customer(string? name, string? email, string? phone, string? notes) =>
        new FieldErrors()
            .Length("name", name, RuleSet.NameMin, RuleSet.NameMax)
            .Email("email", email)
            .Phone("phone", phone)
            .Custom("notes", notes is { Length: > RuleSet.MessageMax },
                $"notes must be at most {RuleSet.MessageMax} characters.");

    /// <summary>
    /// The time: on an offered slot, far enough ahead, and inside the horizon the desk books to. Null when the start
    /// is acceptable, so a caller can carry on; otherwise the standard field-error answer for <c>startsAt</c>.
    /// </summary>
    public static IResult? RefuseStart(DateTimeOffset start, ViewingSchedule schedule)
    {
        if (!schedule.IsSlotStart(start))
            return new FieldErrors().Custom("startsAt", true, "Pick one of the offered times.").Problem();
        if (start < schedule.Earliest)
            return new FieldErrors().Custom("startsAt", true,
                $"An appointment needs at least {schedule.LeadTimeHours} hours notice.").Problem();
        if (start >= schedule.DayEndUtc(schedule.FirstDay.AddDays(schedule.DaysAhead - 1)))
            return new FieldErrors().Custom("startsAt", true, "That date is too far ahead.").Problem();
        return null;
    }

    /// <summary>
    /// True when the unit or the person is already booked over that window. <paramref name="ignoreId"/> is the
    /// appointment being moved, which must not count as a clash with itself.
    /// </summary>
    public static async Task<bool> IsBusyAsync(AppDbContext db, Guid propertyId, Guid? ownerId,
        DateTimeOffset start, DateTimeOffset end, Guid? ignoreId, CancellationToken ct)
    {
        // A short window keeps the overlap test in memory, where a duration stored per row is easy to honour.
        var rows = await db.Viewings.AsNoTracking()
            .Where(v => (v.Status == ViewingStatus.Requested || v.Status == ViewingStatus.Confirmed)
                        && v.StartsAt >= start.AddHours(-4) && v.StartsAt <= end.AddHours(4)
                        && (ignoreId == null || v.Id != ignoreId))
            .Select(v => new { v.StartsAt, v.DurationMinutes, v.PropertyId, v.OwnerId })
            .ToListAsync(ct);

        return rows.Any(v => (v.PropertyId == propertyId || (ownerId is not null && v.OwnerId == ownerId))
                             && v.StartsAt < end && v.StartsAt.AddMinutes(v.DurationMinutes) > start);
    }

    /// <summary>
    /// True when this person already has an appointment starting at that moment. Handing an existing appointment to
    /// somebody asks this and not the unit question: the appointment already holds its own slot on its unit, so what
    /// can refuse the hand-over is the person's own diary - the one appointment per person per time the database
    /// itself refuses, which would otherwise reach the desk as a server error.
    /// </summary>
    public static Task<bool> IsPersonBookedAtAsync(AppDbContext db, Guid ownerId, DateTimeOffset startsAt,
        Guid? ignoreId, CancellationToken ct) =>
        db.Viewings.AsNoTracking().AnyAsync(v =>
            v.OwnerId == ownerId && v.StartsAt == startsAt && (ignoreId == null || v.Id != ignoreId)
            && (v.Status == ViewingStatus.Requested || v.Status == ViewingStatus.Confirmed), ct);

    /// <summary>The next few openings, so a refusal can offer something to click instead of only saying no.</summary>
    public static async Task<IReadOnlyList<DateTimeOffset>> NextFreeAsync(AppDbContext db, Guid propertyId,
        Guid? ownerId, DateTimeOffset after, ViewingSchedule schedule, Guid? ignoreId, CancellationToken ct)
    {
        // One query for the whole horizon, then the overlap test in memory, instead of a query per candidate slot.
        var lastDay = schedule.FirstDay.AddDays(schedule.DaysAhead - 1);
        var rows = await db.Viewings.AsNoTracking()
            .Where(v => (v.Status == ViewingStatus.Requested || v.Status == ViewingStatus.Confirmed)
                        && v.StartsAt >= schedule.DayStartUtc(schedule.FirstDay) && v.StartsAt < schedule.DayEndUtc(lastDay)
                        && (ignoreId == null || v.Id != ignoreId))
            .Select(v => new { v.StartsAt, v.DurationMinutes, v.PropertyId, v.OwnerId })
            .ToListAsync(ct);

        var free = new List<DateTimeOffset>();
        foreach (var day in schedule.Days(schedule.DaysAhead))
        {
            foreach (var slot in schedule.SlotsFor(day))
            {
                if (slot <= after || slot < schedule.Earliest) continue;
                var end = slot.AddMinutes(schedule.SlotMinutes);
                var clash = rows.Any(v => (v.PropertyId == propertyId || (ownerId is not null && v.OwnerId == ownerId))
                                          && v.StartsAt < end && v.StartsAt.AddMinutes(v.DurationMinutes) > slot);
                if (clash) continue;
                free.Add(slot);
                if (free.Count == 3) return free;
            }
        }
        return free;
    }

    /// <summary>The 409 the two callers share, with the same shape the public booking already answers.</summary>
    public static IResult Taken(IReadOnlyList<DateTimeOffset> next, ViewingSchedule schedule) =>
        Results.Problem(
            title: "That time is just taken",
            detail: next.Count == 0
                ? "That time is no longer free. Pick another slot."
                : $"That time is no longer free. The next openings are {string.Join(", ", next.Select(schedule.Label))}.",
            statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?> { ["alternatives"] = next });
}
