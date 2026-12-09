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
        .RequireAuthorization("Staff");

        var admin = app.MapGroup("/admin/billing").WithTags("Admin: Billing").RequireAuthorization("Admin")
            .AddEndpointFilter(Enhance.Api.Features.Permissions.ComponentGuard.Require("admin.billing"));

        admin.MapPut("/subscription", async (ChangePlanRequest request, AppDbContext db, CancellationToken ct) =>
        {
            var plan = await db.Plans.FirstOrDefaultAsync(p => p.Code == request.PlanCode, ct);
            if (plan is null) return ApiResults.NotFound($"Plan '{request.PlanCode}' not found.");

            var subscription = await db.Subscriptions.OrderByDescending(s => s.CreatedAt).FirstOrDefaultAsync(ct);
            if (subscription is null)
            {
                subscription = new Subscription { PlanId = plan.Id };
                db.Subscriptions.Add(subscription);
            }

            subscription.PlanId = plan.Id;
            subscription.Amount = subscription.Currency == "USD" ? plan.PriceUsd : plan.PriceEgp;
            subscription.Status = Enum.TryParse<SubscriptionStatus>(request.Status, true, out var status)
                ? status
                : SubscriptionStatus.Active;
            subscription.CurrentPeriodStart = DateTimeOffset.UtcNow;
            subscription.CurrentPeriodEnd = DateTimeOffset.UtcNow.AddMonths(Math.Max(1, plan.IntervalMonths));
            subscription.UpdatedAt = DateTimeOffset.UtcNow;
            if (subscription.Status == SubscriptionStatus.Canceled) subscription.CanceledAt = DateTimeOffset.UtcNow;

            await db.SaveChangesAsync(ct);
            return Results.Ok(new { subscription.Id, plan = plan.Code, subscription.Status, subscription.CurrentPeriodEnd });
        })
        .WithName("ChangePlan");

        return app;
    }
}
