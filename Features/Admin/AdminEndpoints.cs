using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Admin;

public sealed record AdminOverviewDto(
    int Properties, int PublishedProperties, int Projects, int Leads, int NewLeads, int Users, int ActiveUsers,
    int MediaAssets, long StorageBytes, int Campaigns, int Translations, string Tenant, int Tenants);

public sealed record AdminUserDto(Guid Id, string Email, string FullName, string? JobTitle, bool IsActive,
    string[] Roles, DateTimeOffset CreatedAt, string? AvatarUrl);

public sealed record CreateUserRequest(string Email, string FullName, string Password, string Role, string? JobTitle);

public sealed record SetActiveRequest(bool IsActive);

public sealed record TenantDto(Guid Id, string Slug, string Name, string? PrimaryDomain, bool UsesDedicatedDatabase, string Plan, bool IsActive);

public sealed record AudiencePreviewDto(int Users, int Leads, int Everyone);

public static class AdminEndpoints
{
    public static IEndpointRouteBuilder MapAdminEndpoints(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/admin").WithTags("Admin").RequireAuthorization("Admin");

        admin.MapGet("/overview", async (AppDbContext db, ITenantInfo tenantInfo, CancellationToken ct) =>
        {
            var overview = new AdminOverviewDto(
                await db.Properties.CountAsync(ct),
                await db.Properties.CountAsync(p => p.IsPublished, ct),
                await db.Projects.CountAsync(ct),
                await db.Leads.CountAsync(ct),
                await db.Leads.CountAsync(l => l.Status == LeadStatus.New, ct),
                await db.Users.CountAsync(ct),
                await db.Users.CountAsync(u => u.IsActive, ct),
                await db.MediaAssets.CountAsync(ct),
                await db.MediaAssets.SumAsync(m => (long?)m.SizeBytes, ct) ?? 0,
                await db.EmailCampaigns.CountAsync(ct),
                await db.Translations.CountAsync(ct),
                tenantInfo.Slug,
                await db.Tenants.CountAsync(t => t.IsActive, ct));
            return Results.Ok(overview);
        });

        admin.MapGet("/users", async (AppDbContext db, CancellationToken ct, int page = 1, int pageSize = 25) =>
        {
            var (currentPage, size, skip) = Paging.Normalize(page, pageSize);
            var total = await db.Users.CountAsync(ct);
            var users = await db.Users.AsNoTracking().OrderByDescending(u => u.CreatedAt).Skip(skip).Take(size).ToListAsync(ct);
            var ids = users.Select(u => u.Id).ToList();
            var roles = await (from ur in db.UserRoles join r in db.Roles on ur.RoleId equals r.Id
                               where ids.Contains(ur.UserId)
                               select new { ur.UserId, Role = r.Name }).ToListAsync(ct);

            var mapped = users.Select(u => new AdminUserDto(u.Id, u.Email ?? string.Empty, u.FullName, u.JobTitle, u.IsActive,
                roles.Where(r => r.UserId == u.Id).Select(r => r.Role ?? string.Empty).ToArray(), u.CreatedAt, u.AvatarUrl)).ToList();
            return Results.Ok(new PagedResult<AdminUserDto>(mapped, currentPage, size, total));
        });

        admin.MapPost("/users", async (CreateUserRequest request, UserManager<AppUser> users, CancellationToken ct) =>
        {
            var role = string.IsNullOrWhiteSpace(request.Role) ? "Editor" : request.Role;
            var errors = new FieldErrors()
                .Email("email", request.Email)
                .Length("fullName", request.FullName ?? request.Email, RuleSet.NameMin, RuleSet.NameMax)
                .Length("password", request.Password, RuleSet.PasswordMin, RuleSet.PasswordMax)
                .In("role", role, RuleSet.Roles)
                .Custom("jobTitle", request.JobTitle is { Length: > 80 }, "jobTitle must be at most 80 characters.");
            if (errors.Any) return errors.Problem();

            var user = new AppUser
            {
                UserName = request.Email.Trim(),
                Email = request.Email.Trim(),
                FullName = string.IsNullOrWhiteSpace(request.FullName) ? request.Email.Trim() : request.FullName.Trim(),
                JobTitle = request.JobTitle,
                EmailConfirmed = true
            };
            var created = await users.CreateAsync(user, request.Password);
            if (!created.Succeeded) return ApiResults.BadRequest(string.Join(" ", created.Errors.Select(e => e.Description)));
            await users.AddToRoleAsync(user, role);
            return Results.Created($"/api/admin/users/{user.Id}", new { user.Id, user.Email, role });
        });

        admin.MapPatch("/users/{id:guid}/active", async (Guid id, SetActiveRequest request, UserManager<AppUser> users, CancellationToken ct) =>
        {
            var user = await users.FindByIdAsync(id.ToString());
            if (user is null) return ApiResults.NotFound("User not found.");
            user.IsActive = request.IsActive;
            await users.UpdateAsync(user);
            return Results.NoContent();
        });

        admin.MapGet("/tenants", async (AppDbContext db, CancellationToken ct) =>
        {
            var tenants = await db.Tenants.AsNoTracking().OrderBy(t => t.CreatedAt).ToListAsync(ct);
            return Results.Ok(tenants.Select(t => new TenantDto(t.Id, t.Slug, t.Name, t.PrimaryDomain,
                !string.IsNullOrWhiteSpace(t.ConnectionString), t.Plan, t.IsActive)).ToList());
        });

        admin.MapGet("/audiences", async (AppDbContext db, CancellationToken ct) =>
        {
            var users = await db.Users.CountAsync(u => u.IsActive && u.Email != null, ct);
            var leads = await db.Leads.Where(l => l.Status != LeadStatus.Spam).Select(l => l.Email).Distinct().CountAsync(ct);
            return Results.Ok(new AudiencePreviewDto(users, leads, users + leads));
        });

        return app;
    }
}

public interface ITenantInfo
{
    string Slug { get; }
}
