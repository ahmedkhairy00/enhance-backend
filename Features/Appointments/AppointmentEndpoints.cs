using System.Security.Claims;
using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Enhance.Api.Features.Teams;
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
/// Who may see whose book is not decided here. <see cref="TeamScope"/> answers it from the caller's team, and the
/// component permission narrows that answer inside the team; the viewings list and the sales desk ask the same two
/// questions, so the three screens cannot disagree about who is on a manager's desk.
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
            CancellationToken ct, DateOnly? from = null, DateOnly? to = null, Guid? brokerId = null,
            bool includeCancelled = false) =>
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
            // An appointment that cannot happen does not take a slot in the month and is not counted against anybody.
            // The cancelled rows are still there, and still readable when the caller asks for them, because the reason a
            // viewing fell through is part of the record; what they must not do is sit in the grid as if it were booked.
            var visible = includeCancelled ? range : range.Where(v => v.Status != ViewingStatus.Cancelled);
            IQueryable<Viewing> query = visible.Include(v => v.Property).Include(v => v.Owner);
            if (target is { } owner)
            {
                query = query.Where(v => v.OwnerId == owner);
            }
            else if (!access.SeesAll)
            {
                // The team's desk is the team's people plus the work nobody owns yet on the units the team works.
                // Another team's appointments are not in this workspace's answer at all.
                var people = access.VisibleUserIds;
                var units = access.ManagedMemberIds;
                query = query.Where(v =>
                    (v.OwnerId != null && people.Contains(v.OwnerId.Value))
                    || (v.OwnerId == null && v.Property != null && v.Property.AgentId != null &&
                        units.Contains(v.Property.AgentId.Value)));
            }

            var rows = await query.OrderBy(v => v.StartsAt).ToListAsync(ct);

            // The chips count the whole team even when the grid has been narrowed to one person, so a broker's count
            // does not collapse to zero the moment somebody opens their day. Only a caller holding the team calendar
            // is given those numbers: who else is busy is part of what the switch buys.
            Dictionary<Guid, int> byOwner;
            int unassigned;
            if (access.SeesMoreThanSelf)
            {
                var people = access.VisibleUserIds;
                var units = access.ManagedMemberIds;
                var desk = access.SeesAll
                    ? visible
                    : visible.Where(v => v.OwnerId != null && people.Contains(v.OwnerId.Value));
                byOwner = await desk.Where(v => v.OwnerId != null)
                    .GroupBy(v => v.OwnerId!.Value)
                    .Select(group => new { OwnerId = group.Key, Count = group.Count() })
                    .ToDictionaryAsync(row => row.OwnerId, row => row.Count, ct);
                unassigned = await visible.CountAsync(v => v.OwnerId == null && (access.SeesAll ||
                    (v.Property != null && v.Property.AgentId != null && units.Contains(v.Property.AgentId.Value))), ct);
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
                schedule.TimeZoneId, start, end, access.ViewerId, access.SeesMoreThanSelf, target,
                unassigned, rows.Count, brokers,
                AppointmentCalendar.Group(rows, first, days, schedule.Zone)));
        })
        .WithName("GetAppointmentCalendar");

        // Booking from the back office: the desk writes the appointment straight onto a broker's diary. The customer
        // details and the time are checked by the same rules the public form uses; who it may be booked for is the
        // team boundary, not a second rule.
        appointments.MapPost("/", async (AppointmentBookingRequest request, AppDbContext db, ViewingSchedule schedule,
            ClaimsPrincipal principal, CancellationToken ct) =>
        {
            var access = await AppointmentScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();

            var errors = AppointmentBooking.Customer(request.Name, request.Email, request.Phone, request.Notes);
            if (errors.Any) return errors.Problem();

            var property = await db.Properties.AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == request.PropertyId, ct);
            if (property is null)
                return new FieldErrors().Custom("propertyId", true,
                    "propertyId must be a unit in this workspace.").Problem();

            var start = request.StartsAt.ToUniversalTime();
            if (AppointmentBooking.RefuseStart(start, schedule) is { } refused) return refused;

            var broker = request.BrokerId ?? access.ViewerId;
            if (!access.CoversPerson(broker))
                return ApiResults.Forbidden("You can book on your own diary. A workspace admin can open the team's for you.");

            var end = start.AddMinutes(schedule.SlotMinutes);
            if (await AppointmentBooking.IsBusyAsync(db, property.Id, broker, start, end, null, ct))
                return AppointmentBooking.Taken(
                    await AppointmentBooking.NextFreeAsync(db, property.Id, broker, start, schedule, null, ct), schedule);

            var viewing = new Viewing
            {
                PropertyId = property.Id,
                Name = request.Name.Trim(),
                Email = request.Email.Trim().ToLowerInvariant(),
                Phone = string.IsNullOrWhiteSpace(request.Phone) ? null : request.Phone.Trim(),
                Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
                StartsAt = start,
                DurationMinutes = schedule.SlotMinutes,
                // The desk booked it while the customer was on the phone, so the appointment is already agreed with
                // both sides. A booking that arrives through the public form still starts as a request.
                Status = ViewingStatus.Confirmed,
                OwnerId = broker
            };
            db.Viewings.Add(viewing);
            await db.SaveChangesAsync(ct);

            viewing.Property = property;
            viewing.Owner = await db.Users.AsNoTracking().FirstOrDefaultAsync(user => user.Id == broker, ct);
            return Results.Created($"/api/admin/appointments/{viewing.Id}", viewing.ToDto());
        })
        .WithName("CreateAppointment");

        // Taking an appointment off the calendar for good. Cancelling is for a viewing that was booked and fell
        // through; this is for the row that should never have been in the diary at all - typed into the wrong book, a
        // duplicate, a test. Admin only, because it is the one operation on somebody's diary that cannot be undone.
        appointments.MapDelete("/{id:guid}", async (Guid id, AppDbContext db, ClaimsPrincipal principal,
            CancellationToken ct) =>
        {
            var access = await AppointmentScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();

            var viewing = await db.Viewings.FirstOrDefaultAsync(v => v.Id == id, ct);
            if (viewing is null) return ApiResults.NotFound("Appointment not found.");

            db.Viewings.Remove(viewing);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        })
        .RequireAuthorization("Admin")
        .WithName("DeleteAppointment");

        // Moving an appointment to another time. The caller has to be allowed to touch this appointment at all -
        // the same question the status route asks - and the new time has to pass the same rules create passes, so a
        // broker can move their own diary without gaining the power to move a colleague's.
        // A wrong path that blames the calendar is worse than a bare refusal: the status of an appointment is written
        // at /api/admin/viewings/{id}/status, and a caller who patches this path with a real viewing id used to get
        // "that appointment is not on the calendar" - which sends them looking for a row that is there. This answers
        // the path question when the row exists, and says the row is missing only when it is.
        appointments.MapPatch("/{id:guid}/status", async (Guid id, AppDbContext db, CancellationToken ct) =>
        {
            var exists = await db.Viewings.AsNoTracking().AnyAsync(v => v.Id == id, ct);
            if (!exists) return ApiResults.NotFound("That appointment is not on the calendar.");
            return ApiResults.BadRequest(
                $"An appointment's status is written at PATCH /api/admin/viewings/{id}/status, not on this path.");
        })
        .WithName("SetAppointmentStatusWrongPath");

        appointments.MapPatch("/{id:guid}/time", async (Guid id, AppointmentMoveRequest request, AppDbContext db,
            ViewingSchedule schedule, ClaimsPrincipal principal, CancellationToken ct) =>
        {
            var viewing = await db.Viewings.Include(v => v.Property).Include(v => v.Owner)
                .FirstOrDefaultAsync(v => v.Id == id, ct);
            if (viewing is null) return ApiResults.NotFound("That appointment is not on the calendar.");

            var access = await AppointmentScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();
            if (!access.CoversOwner(viewing.OwnerId) &&
                !(viewing.OwnerId is null && access.CoversUnassigned(viewing.Property?.AgentId)))
                return ApiResults.Forbidden("That appointment belongs to another advisor.");

            if (viewing.Status is not (ViewingStatus.Requested or ViewingStatus.Confirmed))
                return ApiResults.Conflict(
                    $"A viewing that is {viewing.Status.ToString().ToLowerInvariant()} cannot be moved.");

            var start = request.StartsAt.ToUniversalTime();
            if (AppointmentBooking.RefuseStart(start, schedule) is { } refused) return refused;

            var end = start.AddMinutes(schedule.SlotMinutes);
            if (await AppointmentBooking.IsBusyAsync(db, viewing.PropertyId, viewing.OwnerId, start, end, viewing.Id, ct))
                return AppointmentBooking.Taken(
                    await AppointmentBooking.NextFreeAsync(db, viewing.PropertyId, viewing.OwnerId, start, schedule,
                        viewing.Id, ct), schedule);

            viewing.StartsAt = start;
            viewing.DurationMinutes = schedule.SlotMinutes;
            await db.SaveChangesAsync(ct);
            return Results.Ok(viewing.ToDto());
        })
        .WithName("MoveAppointment");

        return app;
    }

    /// <summary>
    /// The people the calendar can be narrowed to: the desk's roles, plus anyone who owns an appointment in the
    /// range, one row per person whatever number of roles they hold. A caller without the team privilege is the only
    /// person on their own roster, because the list of colleagues and their counts is part of what the switch buys.
    /// </summary>
    private static async Task<List<AppointmentPerson>> RosterAsync(AppDbContext db, IReadOnlyList<Guid> owners,
        TeamAccess access, CancellationToken ct)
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
            .Where(person => access.CoversPerson(person.Id))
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
