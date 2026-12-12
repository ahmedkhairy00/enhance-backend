using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Infrastructure.Subscriptions;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Billing;

public sealed record PlanDto(Guid Id, string Code, string Name, string? Description, decimal PriceEgp, decimal PriceUsd,
    int IntervalMonths, int MaxProperties, int MaxProjects, int MaxUsers, int MaxStorageMb, int MaxLanguages,
    bool AllowsCampaigns, bool AllowsCustomDomain, IReadOnlyList<PlanFeatureDto> Features);
public sealed record ChangePlanRequest(string PlanCode, string? Status);

public static class BillingEndpoints
{
    public static IEndpointRouteBuilder MapBillingEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/billing/plans", async (AppDbContext db, CancellationToken ct) =>
        {
            var plans = await db.Plans.AsNoTracking().Include(p => p.Features)
                .Where(p => p.IsActive).OrderBy(p => p.SortOrder).ToListAsync(ct);

            return Results.Ok(plans.Select(p => new PlanDto(p.Id, p.Code, p.Name, p.Description, p.PriceEgp, p.PriceUsd,
                p.IntervalMonths, p.MaxProperties, p.MaxProjects, p.MaxUsers, p.MaxStorageMb, p.MaxLanguages,
                p.AllowsCampaigns, p.AllowsCustomDomain,
                p.Features.OrderBy(f => f.SortOrder).Select(f => new PlanFeatureDto(f.Label, f.IsIncluded)).ToList())));
        })
        .WithName("GetPlans")
        .AllowAnonymous();

        app.MapGet("/billing/subscription", async (EntitlementService entitlements, CancellationToken ct) =>
            Results.Ok(await entitlements.SnapshotAsync(ct)))
        .WithName("GetSubscription")
        // What the workspace is on, what it costs and what it is allowed is the person paying for it: an admin or a
        // manager. A broker does not need the plan, and the sidebar entry disappears with the answer rather than
        // being hidden in the front.
        .RequireAuthorization("Manager");

        // A plan or a status is the platform console's call, not the workspace's: an Admin who could put their
        // own workspace on any plan with no payment and no approval is a change nobody agreed to. The switch now
        // lives at PUT /api/platform/workspaces/{id}/subscription behind the console grant, and reading the
        // subscription stays here so a workspace still sees what it is on.

        return app;
    }
}
