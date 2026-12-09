using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Features.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Platform;

public sealed record PlatformWorkspaceDto(Guid Id, string Name, string Slug, bool IsActive, DateTimeOffset CreatedAt,
    string Plan, int Users, int Properties, int Projects, int Leads, int Campaigns);

public sealed record PlatformWorkspacePageDto(IReadOnlyList<PlatformWorkspaceDto> Items, int Page, int PageSize,
    int Total, int TotalPages);

public sealed record PlatformWorkspaceTotalsDto(int Total, int Active, int Inactive, int CreatedLast30Days);

public sealed record PlatformSummaryDto(PlatformWorkspaceTotalsDto Workspaces, int Users, int Properties, int Projects,
    int Leads, int Campaigns, long StorageBytes);

public sealed record CreateWorkspaceRequest(string CompanyName, string FullName, string Email, string Password,
    string? PlanCode);

public sealed record SetWorkspaceActiveRequest(bool IsActive);

/// <summary>
/// The operator's console: every workspace on the platform, what is inside each one, and the two actions that
/// belong to the platform rather than to a workspace (create one, switch one off).
///
/// This is the only place in the application that reads across workspaces, and it does it in one narrow way:
/// <c>IgnoreQueryFilters</c> is used on aggregate COUNT subqueries and nowhere else, so what leaves this surface
/// is a number per workspace, never a row of another workspace's data. The tenant filter is not lifted for the
/// workspace rows themselves, because Tenant is a global table and needs no lifting.
///
/// Access is the PlatformOwner role, which signup never grants and a workspace admin cannot assign (the create
/// user route accepts only Admin, Manager, Sales, Editor and Customer). The tenant binding still runs, so the
/// caller is pinned to the workspace their token was signed for; the role is what widens the view, not a header.
/// </summary>
public static class PlatformEndpoints
{
    public static IEndpointRouteBuilder MapPlatformEndpoints(this IEndpointRouteBuilder app)
    {
        var platform = app.MapGroup("/platform").WithTags("Platform").RequireAuthorization("PlatformOwner");

        platform.MapGet("/summary", async (AppDbContext db, CancellationToken ct) =>
        {
            var total = await db.Tenants.CountAsync(ct);
            var active = await db.Tenants.CountAsync(t => t.IsActive, ct);
            var since = DateTimeOffset.UtcNow.AddDays(-30);

            return Results.Ok(new PlatformSummaryDto(
                new PlatformWorkspaceTotalsDto(total, active, total - active, await db.Tenants.CountAsync(t => t.CreatedAt >= since, ct)),
                await db.Users.IgnoreQueryFilters().CountAsync(u => u.DeletedAt == null, ct),
                await db.Properties.IgnoreQueryFilters().CountAsync(p => p.DeletedAt == null, ct),
                await db.Projects.IgnoreQueryFilters().CountAsync(p => p.DeletedAt == null, ct),
                await db.Leads.IgnoreQueryFilters().CountAsync(l => l.DeletedAt == null, ct),
                await db.EmailCampaigns.IgnoreQueryFilters().CountAsync(ct),
                await db.MediaAssets.IgnoreQueryFilters().SumAsync(m => (long?)m.SizeBytes, ct) ?? 0));
        })
        .WithName("PlatformSummary");

        platform.MapGet("/workspaces", async (AppDbContext db, CancellationToken ct, int page = 1, int pageSize = 25,
            string? search = null, string? status = null) =>
        {
            var (currentPage, size, skip) = Paging.Normalize(page, pageSize);

            var tenants = db.Tenants.AsNoTracking().AsQueryable();
            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim();
                tenants = tenants.Where(t => t.Name.Contains(term) || t.Slug.Contains(term));
            }
            if (string.Equals(status, "active", StringComparison.OrdinalIgnoreCase)) tenants = tenants.Where(t => t.IsActive);
            if (string.Equals(status, "inactive", StringComparison.OrdinalIgnoreCase)) tenants = tenants.Where(t => !t.IsActive);

            var total = await tenants.CountAsync(ct);
            var items = await Project(db, tenants.OrderBy(t => t.CreatedAt).ThenBy(t => t.Slug))
                .Skip(skip).Take(size).ToListAsync(ct);

            return Results.Ok(new PlatformWorkspacePageDto(items, currentPage, size, total,
                (int)Math.Ceiling(total / (double)size)));
        })
        .WithName("PlatformWorkspaces");

        platform.MapPost("/workspaces", async (CreateWorkspaceRequest request, AppDbContext db, WorkspaceFactory factory,
            CancellationToken ct) =>
        {
            // One row through the same factory signup and the bulk route use, so a workspace made here is made
            // exactly like any other: slug, trial subscription, owner account, page, menu and brand identity.
            var result = await factory.CreateAsync(
                [new WorkspaceRow(request.CompanyName, request.FullName, request.Email, request.Password, request.PlanCode)],
                null, false, ct);

            var outcome = result.Results.FirstOrDefault();
            if (outcome is null) return ApiResults.BadRequest("Send the company, the owner's name, an email and a password.");

            switch (outcome.Status)
            {
                case "created":
                {
                    var tenant = await db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Slug == outcome.Slug, ct);
                    if (tenant is null) return ApiResults.Conflict("The workspace was created but could not be read back.");
                    var row = await Project(db, db.Tenants.AsNoTracking().Where(t => t.Id == tenant.Id)).FirstAsync(ct);
                    return Results.Created($"/api/platform/workspaces/{tenant.Id}", row);
                }
                case "skipped":
                    return ApiResults.Conflict(outcome.Reason ?? "That email already has an account.");
                default:
                    return Results.Problem(title: "Workspace not created", detail: outcome.Reason ?? "The row was refused.",
                        statusCode: StatusCodes.Status422UnprocessableEntity);
            }
        })
        .WithName("PlatformCreateWorkspace");

        platform.MapPatch("/workspaces/{id:guid}/active", async (Guid id, SetWorkspaceActiveRequest request,
            AppDbContext db, CancellationToken ct) =>
        {
            var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Id == id, ct);
            if (tenant is null) return ApiResults.NotFound("Workspace not found.");

            // Switching off the workspace the operator is signed in to would close the console behind them.
            if (id == db.CurrentTenantId && !request.IsActive)
                return ApiResults.BadRequest("That is the workspace this session belongs to; sign in from another one to switch it off.");

            tenant.IsActive = request.IsActive;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        })
        .WithName("PlatformSetWorkspaceActive");

        return app;
    }

    /// <summary>
    /// One workspace with what is inside it. Every number is a correlated COUNT in the statement, so the database
    /// answers it and no list of another workspace's rows is ever built in memory. Soft deleted rows are excluded
    /// by hand, because lifting the query filter lifts that half of it too.
    /// </summary>
    private static IQueryable<PlatformWorkspaceDto> Project(AppDbContext db, IQueryable<Tenant> tenants) =>
        tenants.Select(t => new PlatformWorkspaceDto(
            t.Id, t.Name, t.Slug, t.IsActive, t.CreatedAt, t.Plan,
            db.Users.IgnoreQueryFilters().Count(u => u.TenantId == t.Id && u.DeletedAt == null),
            db.Properties.IgnoreQueryFilters().Count(p => p.TenantId == t.Id && p.DeletedAt == null),
            db.Projects.IgnoreQueryFilters().Count(p => p.TenantId == t.Id && p.DeletedAt == null),
            db.Leads.IgnoreQueryFilters().Count(l => l.TenantId == t.Id && l.DeletedAt == null),
            db.EmailCampaigns.IgnoreQueryFilters().Count(c => c.TenantId == t.Id)));
}
