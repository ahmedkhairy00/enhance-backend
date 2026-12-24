using System.Security.Claims;
using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Enhance.Api.Features.Appointments;
using Enhance.Api.Infrastructure.Leads;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Viewings;

/// <summary>
/// Real viewings: the customer picks a property and a free time, and the appointment lands on the calendar of
/// the salesperson who owns that property. Nothing here is an enquiry disguised as a booking.
/// </summary>
public static class ViewingEndpoints
{
    private static readonly Dictionary<ViewingStatus, ViewingStatus[]> AllowedTransitions = new()
    {
        [ViewingStatus.Requested] = [ViewingStatus.Confirmed, ViewingStatus.Cancelled],
        [ViewingStatus.Confirmed] = [ViewingStatus.Completed, ViewingStatus.Cancelled, ViewingStatus.NoShow],
        [ViewingStatus.Cancelled] = [ViewingStatus.Requested],
        [ViewingStatus.Completed] = [],
        [ViewingStatus.NoShow] = []
    };

    public static IEndpointRouteBuilder MapViewingEndpoints(this IEndpointRouteBuilder app)
    {
        var viewings = app.MapGroup("/viewings").WithTags("Viewings");

        viewings.MapGet("/availability", async (Guid propertyId, Guid? brokerId, int? days, AppDbContext db,
            ViewingSchedule schedule, LeadRoutingService routing, CancellationToken ct) =>
        {
            var property = await db.Properties.AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == propertyId && p.IsPublished, ct);
            if (property is null) return ApiResults.NotFound("That property is not on the market.");

            var daysAhead = Math.Clamp(days ?? schedule.DaysAhead, 1, schedule.DaysAhead);
            var lastDay = schedule.FirstDay.AddDays(daysAhead - 1);
            var windowStart = schedule.DayStartUtc(schedule.FirstDay);
            var windowEnd = schedule.DayEndUtc(lastDay);
            var busyRows = await LoadBusyAsync(db, windowStart, windowEnd, ct);

            // Who could take this viewing, in the order the routing would choose them. The picker used to ask only
            // whether the unit's own diary was free, and the booking then also needed the advisor the routing picks to
            // be free at that hour - so it offered times it would go on to refuse. A slot is offered only when the unit
            // is free and at least one of these people is free; when the workspace routes to nobody, the unit's own
            // diary is the answer, as it always was.
            var candidates = brokerId is { } named
                ? new List<Guid> { named }
                : (await routing.RankedOwnersAsync(property.Id, property.ProjectId, ct)).Select(row => row.Owner.Id).ToList();

            var slots = new List<ViewingSlotDto>();
            foreach (var day in schedule.Days(daysAhead))
            {
                foreach (var slot in schedule.SlotsFor(day))
                {
                    if (slot < schedule.Earliest) continue;
                    var slotEnd = slot.AddMinutes(schedule.SlotMinutes);
                    slots.Add(new ViewingSlotDto(slot, schedule.Label(slot),
                        SlotIsFree(busyRows, propertyId, candidates, slot, slotEnd)));
                }
            }

            return Results.Ok(new AvailabilityDto(schedule.TimeZoneId, schedule.SlotMinutes, slots));
        })
        .WithName("GetViewingAvailability")
        .AllowAnonymous();

        viewings.MapPost("/", async (ViewingRequest request, AppDbContext db, ViewingSchedule schedule,
            LeadRoutingService routing, ViewingBookingLimiter bookings, CancellationToken ct) =>
        {
            var errors = new FieldErrors()
                .Length("name", request.Name, RuleSet.NameMin, RuleSet.NameMax)
                .Email("email", request.Email)
                .Phone("phone", request.Phone)
                .Custom("notes", request.Notes is { Length: > RuleSet.MessageMax }, $"notes must be at most {RuleSet.MessageMax} characters.")
                .Code("name", "viewing.name_length",
                    new Dictionary<string, object?> { ["min"] = RuleSet.NameMin, ["max"] = RuleSet.NameMax })
                .Code("email", "viewing.email_invalid")
                .Code("phone", "viewing.phone_invalid")
                .Code("notes", "viewing.notes_length", new Dictionary<string, object?> { ["max"] = RuleSet.MessageMax });
            if (errors.Any) return errors.Problem();

            // Same honeypot as the enquiry form: a bot that fills the hidden field gets a quiet ok and no booking.
            if (!string.IsNullOrWhiteSpace(request.Company)) return Results.Ok(new { status = "ignored" });


            var property = await db.Properties.AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == request.PropertyId && p.IsPublished, ct);
            if (property is null)
                return new FieldErrors().Custom("propertyId", true, "propertyId must be a property that is on the market.")
                    .Code("propertyId", "viewing.property_unavailable").Problem();

            var start = request.StartsAt.ToUniversalTime();
            if (!schedule.IsSlotStart(start))
                return new FieldErrors().Custom("startsAt", true, "Pick one of the offered times.")
                    .Code("startsAt", "viewing.slot_not_offered").Problem();
            if (start < schedule.Earliest)
                return new FieldErrors().Custom("startsAt", true, $"A viewing needs at least {schedule.LeadTimeHours} hours notice.")
                    .Code("startsAt", "viewing.lead_time", new Dictionary<string, object?> { ["hours"] = schedule.LeadTimeHours }).Problem();
            var lastDay = schedule.FirstDay.AddDays(schedule.DaysAhead - 1);
            if (start >= schedule.DayEndUtc(lastDay))
                return new FieldErrors().Custom("startsAt", true, "That date is too far ahead.")
                    .Code("startsAt", "viewing.too_far_ahead", new Dictionary<string, object?> { ["days"] = schedule.DaysAhead }).Problem();

            var end = start.AddMinutes(schedule.SlotMinutes);
            var ranked = await routing.RankedOwnersAsync(property.Id, property.ProjectId, ct);
            var candidateIds = ranked.Select(row => row.Owner.Id).ToList();

            // The first person in the routing's order who is free at that hour. The picker promised this hour to the
            // visitor because somebody could take it; this is the somebody. If the first choice is busy elsewhere the
            // enquiry goes to the next one rather than refusing a time the page offered.
            var around = await LoadBusyAsync(db, start.AddHours(-4), end.AddHours(4), ct);
            var pick = ranked.FirstOrDefault(row => OwnerIsFree(around, property.Id, row.Owner.Id, start, end));
            var owner = pick.Owner;
            var reason = owner is null ? "Unowned: waiting for the admin to assign" : pick.Reason;

            if (!SlotIsFree(around, property.Id, candidateIds, start, end))
            {
                var next = await NextFreeAsync(db, property.Id, candidateIds, start, schedule, ct);
                return Results.Problem(
                    title: "That time was just taken",
                    detail: next.Count == 0
                        ? "That time is no longer free. Pick another slot."
                        : $"That time is no longer free. The next openings are {string.Join(", ", next.Select(schedule.Label))}.",
                    statusCode: StatusCodes.Status409Conflict,
                    extensions: new Dictionary<string, object?> { ["alternatives"] = next });
            }

            var lead = new Lead
            {
                Name = request.Name.Trim(),
                Email = request.Email.Trim().ToLowerInvariant(),
                Phone = request.Phone?.Trim(),
                Message = request.Notes?.Trim(),
                Source = "viewing",
                PropertyId = property.Id,
                OwnerId = owner?.Id,
                AssignedAt = owner is null ? null : DateTimeOffset.UtcNow,
                RoutingReason = reason,
                NextStep = $"Meet the customer at {property.Title}",
                NextStepDueAt = start
            };
            db.Leads.Add(lead);

            // The route's policy already counts requests from one address; these count the address on the form. It
            // is taken here - after every other check, and after the slot is known to be free - so that an attempt
            // refused for another reason costs nobody a permit. A visitor who retries because the time was just taken
            // is not a visitor asking twice.
            var ceiling = bookings.CeilingFor(request.Email, db.CurrentTenantId);
            if (ceiling is not null)
                return ApiResults.Coded(StatusCodes.Status429TooManyRequests, "Too many requests",
                    ceiling == "workspace"
                        ? "That email has already asked for several viewings in this workspace this hour. Try again later, or call the office."
                        : "That email has already asked for several viewings this hour. Try again later, or call the office.",
                    ViewingBookingLimiter.TooManyBookings,
                    new Dictionary<string, object?> { ["ceiling"] = ceiling, ["windowHours"] = 1 });
            var viewing = new Viewing
            {
                PropertyId = property.Id,
                Lead = lead,
                Name = lead.Name,
                Email = lead.Email,
                Phone = lead.Phone,
                Notes = lead.Message,
                StartsAt = start,
                DurationMinutes = schedule.SlotMinutes,
                Status = ViewingStatus.Requested,
                OwnerId = owner?.Id
            };
            db.Viewings.Add(viewing);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (IsSlotTaken(ex))
            {
                // Two requests reached the same advisor and the same slot together. The check above is a
                // courtesy that gives a good message when it wins the race; the unique index is what holds
                // when it loses. The answer is the same one the check gives, so the public form can show it.
                var taken = await NextFreeAsync(db, property.Id, candidateIds, start, schedule, ct);
                return Results.Problem(
                    title: "That time was just taken",
                    detail: taken.Count == 0
                        ? "That time is no longer free. Pick another slot."
                        : $"That time is no longer free. The next openings are {string.Join(", ", taken.Select(schedule.Label))}.",
                    statusCode: StatusCodes.Status409Conflict,
                    extensions: new Dictionary<string, object?> { ["alternatives"] = taken });
            }

            if (owner is not null)
                await routing.NotifyOwnerAsync(lead, owner, property.Title, "Enhance", ct);

            viewing.Property = property;
            viewing.Owner = owner;
            return Results.Created($"/api/admin/viewings/{viewing.Id}", viewing.ToDto());
        })
        .WithName("BookViewing")
        .RequireRateLimiting("publicWrites")
        .AllowAnonymous();

        var admin = app.MapGroup("/admin/viewings").WithTags("Admin: Viewings").RequireAuthorization("Staff");

        admin.MapGet("/", async (AppDbContext db, ClaimsPrincipal principal, CancellationToken ct,
            DateTimeOffset? from = null, DateTimeOffset? to = null, bool? mine = null, string? status = null) =>
        {
            var query = db.Viewings.AsNoTracking().Include(v => v.Property).Include(v => v.Owner).AsQueryable();

            // The same switch the team calendar asks: without it a person reads their own diary, and the list is
            // not a way around the calendar.
            var access = await AppointmentScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();
            if (mine == true)
            {
                query = query.Where(v => v.OwnerId == access.ViewerId);
            }
            else if (!access.SeesAll)
            {
                // The team's list is the team's people plus the work nobody owns yet on the units the team works.
                var people = access.VisibleUserIds;
                var units = access.ManagedMemberIds;
                query = query.Where(v =>
                    (v.OwnerId != null && people.Contains(v.OwnerId.Value))
                    || (v.OwnerId == null && v.Property != null && v.Property.AgentId != null &&
                        units.Contains(v.Property.AgentId.Value)));
            }

            if (from is not null) query = query.Where(v => v.StartsAt >= from);
            if (to is not null) query = query.Where(v => v.StartsAt < to);
            if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<ViewingStatus>(status, true, out var parsed))
                query = query.Where(v => v.Status == parsed);

            var items = await query.OrderBy(v => v.StartsAt).Take(500).ToListAsync(ct);
            return Results.Ok(items.Select(v => v.ToDto()).ToList());
        })
        .WithName("ListViewings");

        admin.MapPatch("/{id:guid}/status", async (Guid id, ViewingStatusRequest request, AppDbContext db,
            ClaimsPrincipal principal, CancellationToken ct) =>
        {
            var viewing = await db.Viewings.Include(v => v.Property).Include(v => v.Owner)
                .FirstOrDefaultAsync(v => v.Id == id, ct);
            if (viewing is null) return ApiResults.NotFound("That viewing is not on the calendar.");

            var access = await AppointmentScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();
            if (!access.CoversOwner(viewing.OwnerId) &&
                !(viewing.OwnerId is null && access.CoversUnassigned(viewing.Property?.AgentId)))
                return ApiResults.Forbidden("That appointment belongs to another advisor.");

            if (!Enum.TryParse<ViewingStatus>(request.Status, true, out var next))
                return new FieldErrors().Custom("status", true, $"Unknown status '{request.Status}'.")
                    .Code("status", "viewing.status_unknown").Problem();
            if (!AllowedTransitions[viewing.Status].Contains(next))
                return ApiResults.Conflict($"A viewing that is {viewing.Status.ToString().ToLowerInvariant()} cannot become {next.ToString().ToLowerInvariant()}.");

            viewing.Status = next;
            viewing.StatusReason = request.Reason?.Trim();
            viewing.DecidedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            return Results.Ok(viewing.ToDto());
        })
        .WithName("SetViewingStatus");

        admin.MapPut("/{id:guid}/owner", async (Guid id, ViewingOwnerRequest request, AppDbContext db,
            ViewingSchedule schedule, ClaimsPrincipal principal, CancellationToken ct) =>
        {
            var viewing = await db.Viewings.Include(v => v.Property).Include(v => v.Lead)
                .FirstOrDefaultAsync(v => v.Id == id, ct);
            if (viewing is null) return ApiResults.NotFound("That viewing is not on the calendar.");

            // Handing an appointment to somebody asks the same switch the calendar and the list ask. Without it the
            // list hides a colleague's appointment, so this route must not be the way to take one: an id a person
            // saw before their access was withdrawn would otherwise still be enough to make the appointment theirs.
            // Claiming an appointment nobody owns for yourself is not that - it is picking up unassigned work - and
            // it stays open to anyone who reaches this route.
            var access = await AppointmentScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();
            var claiming = viewing.OwnerId is null && request.OwnerId == access.ViewerId;
            // The appointment being handed out has to be one the caller can already see. Without this the route read
            // the switch and the receiver but never the row: a manager of one team could take another team's
            // appointment by id, and the enquiry travelling with it followed. The status route next door asks exactly
            // this question. Picking up work nobody owns is the exception, and it is the caller's own claim only.
            var inScope = viewing.OwnerId is { } ownedBy
                ? access.CoversOwner(ownedBy)
                : access.CoversUnassigned(viewing.Property?.AgentId) || claiming;
            if (!inScope) return ApiResults.Forbidden("That appointment belongs to another advisor.");
            // A settled appointment is history: the rule the move route keeps, so a cancelled viewing cannot be handed
            // to somebody as if the work were still to be done. Claiming one is refused with the same answer.
            if (viewing.Status is not (ViewingStatus.Requested or ViewingStatus.Confirmed))
                return ApiResults.Conflict(
                    $"A viewing that is {viewing.Status.ToString().ToLowerInvariant()} cannot be reassigned.");
            if (!access.SeesMoreThanSelf && !claiming)
                return ApiResults.Forbidden(
                    "Only someone holding the team calendar can move an appointment that belongs to somebody.");
            if (!access.CoversPerson(request.OwnerId))
                return ApiResults.Forbidden("That person is not on your team.");

            var owner = await db.Users.FirstOrDefaultAsync(u => u.Id == request.OwnerId, ct);
            if (owner is null) return ApiResults.NotFound("That person is not in this workspace.");

            // The diary has to be free before it can take the appointment. Without this the database's own
            // one-appointment-per-person-per-time rule answers with a 500, which tells the person at the desk
            // nothing; the same refusal the booking form gives says what is wrong and what is free instead.
            if (await AppointmentBooking.IsPersonBookedAtAsync(db, owner.Id, viewing.StartsAt, viewing.Id, ct))
                return AppointmentBooking.Taken(
                    await AppointmentBooking.NextFreeAsync(db, viewing.PropertyId, owner.Id, viewing.StartsAt,
                        schedule, viewing.Id, ct), schedule);

            viewing.OwnerId = owner.Id;
            viewing.Owner = owner;
            if (viewing.Lead is not null)
            {
                viewing.Lead.OwnerId = owner.Id;
                viewing.Lead.AssignedAt = DateTimeOffset.UtcNow;
                viewing.Lead.RoutingReason = "Viewing reassigned by hand";
            }
            await db.SaveChangesAsync(ct);
            return Results.Ok(viewing.ToDto());
        })
        .RequireAuthorization("Manager")
        .WithName("AssignViewing");

        return app;
    }

    internal static bool TryGetUserId(ClaimsPrincipal principal, out Guid id) =>
        Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out id);

    /// <summary>
    /// True when the database refused the write because that advisor already holds that slot. Both providers
    /// name the index in their message, so this works on SQL Server and on the SQLite the suite runs on.
    /// </summary>
    private static bool IsSlotTaken(DbUpdateException ex) =>
        ex.ToString().Contains("IX_Viewings_Owner_Slot", StringComparison.OrdinalIgnoreCase) ||
        ex.ToString().Contains("UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase);

    /// <summary>Every booked row in a window, once, so the overlap questions below are answered in memory.</summary>
    private static async Task<List<BusyRow>> LoadBusyAsync(AppDbContext db, DateTimeOffset windowStart,
        DateTimeOffset windowEnd, CancellationToken ct) =>
        (await db.Viewings.AsNoTracking()
            .Where(v => (v.Status == ViewingStatus.Requested || v.Status == ViewingStatus.Confirmed)
                        && v.StartsAt >= windowStart && v.StartsAt < windowEnd)
            .Select(v => new BusyRow(v.StartsAt, v.DurationMinutes, v.PropertyId, v.OwnerId))
            .ToListAsync(ct));

    /// <summary>One booked row, as the overlap tests need it.</summary>
    private sealed record BusyRow(DateTimeOffset StartsAt, int DurationMinutes, Guid? PropertyId, Guid? OwnerId);

    private static bool OwnerIsFree(IReadOnlyList<BusyRow> rows, Guid propertyId, Guid ownerId,
        DateTimeOffset start, DateTimeOffset end) =>
        !rows.Any(v => (v.PropertyId == propertyId || v.OwnerId == ownerId)
                       && v.StartsAt < end && v.StartsAt.AddMinutes(v.DurationMinutes) > start);

    /// <summary>
    /// A slot the picker may offer: the unit is free, and at least one of the people the routing would choose is free
    /// at that hour. With nobody to route to, the unit's own diary is the answer.
    /// </summary>
    private static bool SlotIsFree(IReadOnlyList<BusyRow> rows, Guid propertyId, IReadOnlyCollection<Guid> candidates,
        DateTimeOffset start, DateTimeOffset end)
    {
        if (rows.Any(v => v.PropertyId == propertyId && v.StartsAt < end && v.StartsAt.AddMinutes(v.DurationMinutes) > start))
            return false;
        if (candidates.Count == 0) return true;
        var busy = rows.Where(v => v.OwnerId is { } id && candidates.Contains(id)
                                   && v.StartsAt < end && v.StartsAt.AddMinutes(v.DurationMinutes) > start)
                       .Select(v => v.OwnerId!.Value).ToHashSet();
        return busy.Count < candidates.Count;
    }

    private static async Task<IReadOnlyList<DateTimeOffset>> NextFreeAsync(AppDbContext db, Guid propertyId,
        IReadOnlyCollection<Guid> candidates, DateTimeOffset after, ViewingSchedule schedule, CancellationToken ct)
    {
        // One query for the whole horizon, then the overlap test in memory, instead of a query per candidate slot.
        var lastDay = schedule.FirstDay.AddDays(schedule.DaysAhead - 1);
        var rows = await LoadBusyAsync(db, schedule.DayStartUtc(schedule.FirstDay), schedule.DayEndUtc(lastDay), ct);

        var free = new List<DateTimeOffset>();
        foreach (var day in schedule.Days(schedule.DaysAhead))
        {
            foreach (var slot in schedule.SlotsFor(day))
            {
                if (slot <= after || slot < schedule.Earliest) continue;
                var end = slot.AddMinutes(schedule.SlotMinutes);
                if (!SlotIsFree(rows, propertyId, candidates, slot, end)) continue;
                free.Add(slot);
                if (free.Count == 3) return free;
            }
        }
        return free;
    }
}
