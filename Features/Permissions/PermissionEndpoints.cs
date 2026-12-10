using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using Enhance.Api.Features.Permissions;

namespace Enhance.Api.Features.Permissions;

public sealed record ComponentStateDto(string Key, string Label, string Group, string Description, bool Visible, string Source);
public sealed record MyPermissionsDto(string? Role, IReadOnlyList<ComponentStateDto> Components,
    IReadOnlyList<RouteAccessDto> Routes);
public sealed record PermissionOverrideDto(Guid Id, string ComponentKey, string? RoleName, Guid? UserId, string? UserEmail, bool IsVisible, DateTimeOffset UpdatedAt);
public sealed record SetPermissionRequest(string ComponentKey, string? RoleName, Guid? UserId, bool IsVisible);

public static class PermissionEndpoints
{
    public static IEndpointRouteBuilder MapPermissionEndpoints(this IEndpointRouteBuilder app)
    {
        // Resolution endpoint: the frontend asks once after sign in and hides what comes back false.
        app.MapGet("/permissions/me", async (ClaimsPrincipal principal, AppDbContext db, HttpContext http,
            IAuthorizationService authorization, UserManager<AppUser> users, CancellationToken ct) =>
        {
            Guid? userId = Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var uid) ? uid : null;
            var roles = principal.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList();
            var resolved = await ComponentResolver.ResolveAsync(db, userId, roles, ct);

            var result = ComponentRegistry.All.Select(component =>
            {
                var state = resolved[component.Key];
                return new ComponentStateDto(component.Key, component.Label, component.Group, component.Description,
                    state.Visible, state.Source);
            }).ToList();

            // What this person may actually read, route by route, from the policies the routes themselves carry.
            // A signed out caller gets the components alone: the list of routes is for somebody who has an account.
            var routes = principal.Identity?.IsAuthenticated == true
                ? await RouteAccess.ForAsync(http, principal, db, authorization, ct)
                : Array.Empty<RouteAccessDto>();

            return Results.Ok(new MyPermissionsDto(roles.FirstOrDefault(), result, routes));
        })
        .WithName("GetMyPermissions")
        .AllowAnonymous();

        var admin = app.MapGroup("/admin/permissions").WithTags("Admin: Permissions").RequireAuthorization("Admin")
            .RequireComponent("admin.permissions");

        // `subject` is role:Sales or user:<id>. With it, the server resolves each component's visibility
        // (person override, then role, then visible) so the screen displays the same answer the API enforces.
        admin.MapGet("/", async (string? subject, AppDbContext db, UserManager<AppUser> users, ClaimsPrincipal principal,
            CancellationToken ct) =>
        {
            var overrides = await db.ComponentPermissions.AsNoTracking().OrderBy(o => o.ComponentKey).ToListAsync(ct);
            var userEmails = await db.Users.AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.Email ?? string.Empty, ct);

            Guid? userId = null;
            string? roleName = null;
            if (!string.IsNullOrWhiteSpace(subject))
            {
                if (subject.StartsWith("user:", StringComparison.OrdinalIgnoreCase) && Guid.TryParse(subject[5..], out var parsed))
                {
                    userId = parsed;
                    roleName = await db.UserRoles.Where(r => r.UserId == parsed)
                        .Join(db.Roles, ur => ur.RoleId, r => r.Id, (ur, r) => r.Name)
                        .FirstOrDefaultAsync(ct);
                }
                else if (subject.StartsWith("role:", StringComparison.OrdinalIgnoreCase))
                {
                    roleName = subject[5..];
                }
            }

            // Console components are shown only to a caller who holds them, so a workspace admin never sees a
            // switch that the write guard would refuse.
            var callerId = Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var caller) ? caller : (Guid?)null;
            var callerHolds = await ComponentResolver.ResolveAsync(db, callerId,
                principal.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList(), ct);

            var components = ComponentRegistry.All
                .Where(c => !ComponentRegistry.IsPlatform(c.Key) || (callerHolds.TryGetValue(c.Key, out var held) && held.Visible))
                .Select(c =>
            {
                var own = userId is null ? null : overrides.FirstOrDefault(o => o.ComponentKey == c.Key && o.UserId == userId);
                var byRole = roleName is null ? null : overrides.FirstOrDefault(o => o.ComponentKey == c.Key && o.RoleName == roleName);
                var visible = own?.IsVisible ?? byRole?.IsVisible ?? ComponentRegistry.DefaultVisible(c.Key, c.ModuleKey, roleName is null ? [] : [roleName]);
                var source = own is not null ? "user" : byRole is not null ? "role" : "default";
                return new ComponentStateDto(c.Key, c.Label, c.Group, c.Description, visible, source);
            }).ToList();

            return Results.Ok(new
            {
                subject,
                role = roleName,
                components,
                overrides = overrides.Select(o => new PermissionOverrideDto(o.Id, o.ComponentKey, o.RoleName, o.UserId,
                    o.UserId is null ? null : userEmails.GetValueOrDefault(o.UserId.Value), o.IsVisible, o.UpdatedAt)),
                roles = new[] { "Admin", "Manager", "Sales", "Editor", "Customer" }
            });
        })
        .WithName("ListPermissions");

        // The flat write the current screen still uses. Same table, same answer; it now also records who wrote the
        // row, so the audit column is filled by every write rather than only by the newer per-subject routes.
        admin.MapPut("/", async (SetPermissionRequest request, AppDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
        {
            var errors = new FieldErrors()
                .Custom("componentKey", !ComponentRegistry.Exists(request.ComponentKey), $"componentKey must be a known component, not '{request.ComponentKey}'.")
                .Custom("subject", string.IsNullOrWhiteSpace(request.RoleName) && request.UserId is null, "Set the permission for a role or a user.")
                .Custom("subject", !string.IsNullOrWhiteSpace(request.RoleName) && request.UserId is not null, "Set the permission for a role or a user, not both.")
                .Custom("roleName", !string.IsNullOrWhiteSpace(request.RoleName) && !RuleSet.Roles.Contains(request.RoleName), $"roleName must be one of: {string.Join(", ", RuleSet.Roles)}.");
            if (errors.Any) return errors.Problem();
            if (await PlatformGrantGuard.DenyAsync(db, principal, request.ComponentKey, ct) is { } denied) return denied;

            var existing = await db.ComponentPermissions.FirstOrDefaultAsync(p =>
                p.ComponentKey == request.ComponentKey &&
                p.RoleName == request.RoleName && p.UserId == request.UserId, ct);

            if (existing is null)
            {
                existing = new ComponentPermission
                {
                    ComponentKey = request.ComponentKey,
                    RoleName = string.IsNullOrWhiteSpace(request.RoleName) ? null : request.RoleName,
                    UserId = request.UserId,
                    IsVisible = request.IsVisible,
                    UpdatedByUserId = ActorId(principal)
                };
                db.ComponentPermissions.Add(existing);
            }
            else
            {
                existing.IsVisible = request.IsVisible;
                existing.UpdatedAt = DateTimeOffset.UtcNow;
                existing.UpdatedByUserId = ActorId(principal);
            }

            await db.SaveChangesAsync(ct);
            return Results.Ok(new PermissionOverrideDto(existing.Id, existing.ComponentKey, existing.RoleName, existing.UserId, null, existing.IsVisible, existing.UpdatedAt));
        })
        .WithName("SetPermission");

        admin.MapDelete("/{id:guid}", async (Guid id, AppDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
        {
            var existing = await db.ComponentPermissions.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (existing is null) return ApiResults.NotFound("Permission override not found.");
            if (await PlatformGrantGuard.DenyAsync(db, principal, existing.ComponentKey, ct) is { } denied) return denied;
            db.ComponentPermissions.Remove(existing);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        })
        .WithName("DeletePermission");

        return app;
    }

    private static Guid? ActorId(ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
}
