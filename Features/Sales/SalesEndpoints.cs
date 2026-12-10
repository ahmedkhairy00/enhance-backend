using System.Security.Claims;
using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Features.Appointments;
using Enhance.Api.Features.Viewings;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Sales;

public sealed record SalesCustomerDto(Guid LeadId, string Name, string Email, string? Phone, string Status,
    string? NextStep, DateTimeOffset? NextStepDueAt, bool IsOverdue, string? PropertyTitle, DateTimeOffset CreatedAt);

public sealed record SalesWorkspaceDto(Guid UserId, string Name, string? AvatarUrl, string Role,
    int TodayViewings, int UpcomingViewings, int OpenCustomers, int OverdueFollowUps, int UnassignedViewings,
    IReadOnlyList<ViewingDto> Today, IReadOnlyList<ViewingDto> Upcoming, IReadOnlyList<SalesCustomerDto> Customers);

/// <summary>
/// The salesperson's own desk: their appointments, their viewings and the customers routed to them.
/// A manager may open the same page for somebody else, which is how a manager covers an absent advisor.
/// </summary>
public static class SalesEndpoints
{
    public static IEndpointRouteBuilder MapSalesEndpoints(this IEndpointRouteBuilder app)
    {
        var sales = app.MapGroup("/sales").WithTags("Sales").RequireAuthorization("Staff");

        sales.MapGet("/workspace", async (AppDbContext db, ViewingSchedule schedule, ClaimsPrincipal principal,
            CancellationToken ct, Guid? ownerId = null) =>
        {
            if (!ViewingEndpoints.TryGetUserId(principal, out var me)) return ApiResults.Forbidden();
            var target = ownerId ?? me;

            // Opening a colleague's desk reads their diary, so it asks the same switch the team calendar asks.
            var access = await AppointmentScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();
            if (target != me && !access.CoversPerson(target))
                return ApiResults.Forbidden("Only someone holding the team calendar can open another advisor's desk.");

            var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == target, ct);
            if (user is null) return ApiResults.NotFound("That person is not in this workspace.");

            var role = await (
                from userRole in db.UserRoles
                join r in db.Roles on userRole.RoleId equals r.Id
                where userRole.UserId == target
                select r.Name).FirstOrDefaultAsync(ct) ?? "Staff";

            var todayStart = schedule.DayStartUtc(schedule.FirstDay);
            var todayEnd = schedule.DayEndUtc(schedule.FirstDay);
            var weekEnd = schedule.DayEndUtc(schedule.FirstDay.AddDays(7));

            var mine = db.Viewings.AsNoTracking().Include(v => v.Property).Include(v => v.Owner)
                .Where(v => v.OwnerId == target);

            var today = await mine
                .Where(v => v.StartsAt >= todayStart && v.StartsAt < todayEnd)
                .OrderBy(v => v.StartsAt).ToListAsync(ct);

            var upcoming = await mine
                .Where(v => v.StartsAt >= todayEnd && v.StartsAt < weekEnd)
                .OrderBy(v => v.StartsAt).Take(50).ToListAsync(ct);

            var now = DateTimeOffset.UtcNow;
            var customers = await db.Leads.AsNoTracking().Include(l => l.Property)
                .Where(l => l.OwnerId == target && l.Status != LeadStatus.Closed && l.Status != LeadStatus.Spam)
                .OrderBy(l => l.NextStepDueAt == null).ThenBy(l => l.NextStepDueAt).ThenByDescending(l => l.CreatedAt)
                .Take(50).ToListAsync(ct);

            var openCustomers = await db.Leads.AsNoTracking()
                .CountAsync(l => l.OwnerId == target && l.Status != LeadStatus.Closed && l.Status != LeadStatus.Spam, ct);
            var overdue = customers.Count(l => l.NextStepDueAt is not null && l.NextStepDueAt <= now);
            // Work nobody owns yet is counted for the people who may pick it up: an admin everywhere, a manager on
            // the units their team works. It is the number that tells them there is something waiting.
            var unassigned = access.SeesMoreThanSelf
                ? await db.Viewings.AsNoTracking().CountAsync(v => v.OwnerId == null
                    && (v.Status == ViewingStatus.Requested || v.Status == ViewingStatus.Confirmed)
                    && (access.SeesAll || (v.Property != null && v.Property.AgentId != null &&
                        access.ManagedMemberIds.Contains(v.Property.AgentId.Value))), ct)
                : 0;

            return Results.Ok(new SalesWorkspaceDto(
                user.Id, user.FullName, user.AvatarUrl, role,
                today.Count, upcoming.Count, openCustomers, overdue, unassigned,
                today.Select(v => v.ToDto()).ToList(),
                upcoming.Select(v => v.ToDto()).ToList(),
                customers.Select(l => new SalesCustomerDto(l.Id, l.Name, l.Email, l.Phone,
                    l.Status.ToString().ToLowerInvariant(), l.NextStep, l.NextStepDueAt,
                    l.NextStepDueAt is not null && l.NextStepDueAt <= now, l.Property?.Title, l.CreatedAt)).ToList()));
        })
        .WithName("GetSalesWorkspace");

        return app;
    }
}
