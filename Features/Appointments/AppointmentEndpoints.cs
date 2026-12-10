using System.Security.Claims;
using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Enhance.Api.Features.Permissions;
using Enhance.Api.Features.Viewings;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Appointments;

/// <summary>One person on the roster, before the counts are attached.</summary>
internal sealed record AppointmentPerson(Guid Id, string Name, string? AvatarUrl, string Role);

/// <summary>
/// The team calendar: every appointment in a date range, grouped by the day a person reads, with the people it
/// belongs to. One request answers the whole screen, so the grid, the broker chips and the day list cannot disagree
/// about what is inside the range.
///
/// Who may see whose book is not decided here. It is the component permission, read through
/// <see cref="AppointmentScope"/>, which the viewings list and the sales desk ask as well.
/// </summary>
public static class AppointmentEndpoints
{
    /// <summary>The roles that take appointments. Anyone else is on the roster only if they own one.</summary>
    private static readonly string[] AdvisorRoles = ["Admin", "Manager", "Sales"];

    public static IEndpointRouteBuilder MapAppointmentEndpoints(this IEndpointRouteBuilder app)
    {
        var appointments = app.MapGroup("/admin/appointments").WithTags("Admin: Appointments")
            .RequireAuthorization("Staff");

        appointments.MapGet("/", async (AppDbContext db, ViewingSchedule schedule, ClaimsPrincipal principal,
            CancellationToken ct, DateOnly? from = null, DateOnly? to = null, Guid? brokerId = null) =>
        {
            var access = await AppointmentScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();
            if (!AppointmentScope.Covers(access, brokerId))
                return ApiResults.Forbidden("You can open your own calendar. A workspace admin can give you the team's.");

            var today = DateOnly.FromDateTime(schedule.LocalNow.DateTime);
            var window = AppointmentCalendar.Window(from, to, today);
            if (window is null)
                return ApiResults.BadRequest(
                    $"Ask for a range of at most {AppointmentCalendar.MaxDays} days, ending on or after the day it starts.");

            var (first, days) = window.Value;
            var start = schedule.DayStartUtc(first);
            var end = schedule.DayStartUtc(first.AddDays(days));
            var target = AppointmentScope.Target(access, brokerId);

            var range = db.Viewings.AsNoTracking().Where(v => v.StartsAt >= start && v.StartsAt < end);
            IQueryable<Viewing> query = range.Include(v => v.Property).Include(v => v.Owner);
            if (target is { } owner) query = query.Where(v => v.OwnerId == owner);

            var rows = await query.OrderBy(v => v.StartsAt).ToListAsync(ct);

            // The chips count the whole team even when the grid has been narrowed to one person, so a broker's count
            // does not collapse to zero the moment somebody opens their day. Only a caller holding the team calendar
            // is given those numbers: who else is busy is part of what the switch buys.
            Dictionary<Guid, int> byOwner;
            int unassigned;
            if (access.SeesEveryone)
            {
                byOwner = await range.Where(v => v.OwnerId != null)
                    .GroupBy(v => v.OwnerId!.Value)
                    .Select(group => new { OwnerId = group.Key, Count = group.Count() })
                    .ToDictionaryAsync(row => row.OwnerId, row => row.Count, ct);
                unassigned = await range.CountAsync(v => v.OwnerId == null, ct);
            }
            else
            {
                byOwner = rows.Where(v => v.OwnerId is not null)
                    .GroupBy(v => v.OwnerId!.Value)
                    .ToDictionary(group => group.Key, group => group.Count());
                unassigned = 0;
            }

            var roster = await RosterAsync(db, byOwner.Keys.ToList(), access, ct);
            var brokers = roster
                .Select(person => new AppointmentBrokerDto(person.Id, person.Name, person.AvatarUrl, person.Role,
                    byOwner.GetValueOrDefault(person.Id)))
                .ToList();

            // A workspace can hold a staff member whose role is outside the desk (an editor covering a shift, say).
            // Their own calendar still opens, so the roster carries the caller even when no role would have listed them.
            if (brokers.All(broker => broker.Id != access.ViewerId))
            {
                var viewer = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == access.ViewerId, ct);
                if (viewer is not null)
                    brokers.Add(new AppointmentBrokerDto(viewer.Id, viewer.FullName, viewer.AvatarUrl, string.Empty,
                        byOwner.GetValueOrDefault(viewer.Id)));
            }

            return Results.Ok(new AppointmentCalendarDto(
                schedule.TimeZoneId, start, end, access.ViewerId, access.SeesEveryone, target,
                unassigned, rows.Count, brokers,
                AppointmentCalendar.Group(rows, first, days, schedule.Zone)));
        })
        .WithName("GetAppointmentCalendar");

        return app;
    }

    /// <summary>
    /// The people the calendar can be narrowed to: the desk's roles, plus anyone who owns an appointment in the
    /// range, one row per person whatever number of roles they hold. A caller without the team privilege is the only
    /// person on their own roster, because the list of colleagues and their counts is part of what the switch buys.
    /// </summary>
    private static async Task<List<AppointmentPerson>> RosterAsync(AppDbContext db, IReadOnlyList<Guid> owners,
        AppointmentAccess access, CancellationToken ct)
    {
        var staff = await (
            from userRole in db.UserRoles
            join role in db.Roles on userRole.RoleId equals role.Id
            join user in db.Users on userRole.UserId equals user.Id
            where role.Name != null && AdvisorRoles.Contains(role.Name!)
            select new AppointmentPerson(user.Id, user.FullName, user.AvatarUrl, role.Name!)).ToListAsync(ct);

        var missing = owners.Where(id => staff.All(person => person.Id != id)).ToList();
        if (missing.Count > 0)
        {
            var named = await db.Users.AsNoTracking()
                .Where(user => missing.Contains(user.Id))
                .Select(user => new AppointmentPerson(user.Id, user.FullName, user.AvatarUrl, string.Empty))
                .ToListAsync(ct);
            staff.AddRange(named);
        }

        return staff
            .Where(person => access.SeesEveryone || person.Id == access.ViewerId)
            .GroupBy(person => person.Id)
            .Select(group => group.OrderBy(person => RoleOrder(person.Role)).First())
            .OrderBy(person => RoleOrder(person.Role))
            .ThenBy(person => person.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>The stated order the workspace reads its roles in, so the roster is not alphabetical by accident.</summary>
    private static int RoleOrder(string role) =>
        Array.IndexOf(RuleSet.Roles, role) is var index && index >= 0 ? index : int.MaxValue;
}
