using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace Enhance.Api.Features.Permissions;

public sealed record CatalogueComponentDto(string Key, string Label, string Description);
public sealed record CatalogueModuleDto(string Key, string Label, IReadOnlyList<CatalogueComponentDto> Components);
public sealed record CatalogueRoleDto(string Name, int UserCount, string Label);
public sealed record PermissionCatalogueDto(int ComponentCount, IReadOnlyList<CatalogueModuleDto> Modules, IReadOnlyList<CatalogueRoleDto> Roles);

public sealed record PermissionComponentDto(string Key, string ModuleKey, string Label, string Description,
    bool Visible, string Source, string? InheritedFrom);
public sealed record PermissionCountsDto(int On, int Total, int? Set, int? Overrides);
public sealed record RolePermissionsDto(string Role, IReadOnlyList<PermissionComponentDto> Components, PermissionCountsDto Counts);
/// <summary>
/// <c>Role</c> is the role that decides this person's permissions, kept as a single value for the line the screen
/// already shows. <c>Roles</c> is every role the person actually holds, in the same order the resolver applies
/// them, so the summary and the per-row "inherited from" tags can never name different things: the first entry
/// is the one that won.
/// </summary>
public sealed record UserPermissionsDto(PermissionUserDto User, string? Role, IReadOnlyList<string> Roles,
    IReadOnlyList<PermissionComponentDto> Components, PermissionCountsDto Counts);
public sealed record PermissionUserDto(Guid Id, string FullName, string Email, IReadOnlyList<string> Roles);
public sealed record PermissionRowDto(Guid Id, string ComponentKey, string? RoleName, Guid? UserId, bool IsVisible,
    DateTimeOffset UpdatedAt, Guid? UpdatedByUserId);
public sealed record SwitchRequest(bool IsVisible);
public sealed record ModuleSwitchResult(int Changed, PermissionCountsDto Counts);

/// <summary>
/// One component switched, with the counts as they now stand. The counts come from the same rows a read would
/// return, so a screen that updates its header from this answer cannot be left showing the old total.
/// </summary>
public sealed record PermissionWriteDto(PermissionRowDto Row, PermissionCountsDto Counts);

/// <summary>
/// The privilege screen's API. One component is switched for a role or for a person, and the same table answers
/// /api/permissions/me, so a write here reaches the site navigation with no extra step.
///
/// Roles are read from the identity tables rather than a hardcoded list, and a person with several roles resolves
/// them in one stated order: Admin, then Manager, then Sales, then Editor, then Customer. The response names the role
/// that won, so the screen never has to guess.
/// </summary>
public static class PermissionAdminEndpoints
{
    public static IEndpointRouteBuilder MapPermissionAdminEndpoints(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/admin/permissions").WithTags("Admin: Permissions").RequireAuthorization("Admin")
            .AddEndpointFilter(Enhance.Api.Features.Permissions.ComponentGuard.Require("admin.permissions"));

        // The catalogue is what this caller may hand out. A console component appears only for someone who holds
        // it, so a workspace admin never sees a switch they would be refused for using.
        admin.MapGet("/catalogue", async (AppDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
        {
            var userId = Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var uid) ? uid : (Guid?)null;
            var held = await ComponentResolver.ResolveAsync(db, userId,
                principal.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList(), ct);

            var modules = ComponentRegistry.Modules
                .Select(m => new CatalogueModuleDto(m.Key, m.Label, ComponentRegistry.All
                    .Where(c => c.ModuleKey == m.Key)
                    .Where(c => !ComponentRegistry.IsPlatform(c.Key) || (held.TryGetValue(c.Key, out var state) && state.Visible))
                    .Select(c => new CatalogueComponentDto(c.Key, c.Label, c.Description))
                    .ToList()))
                .Where(m => m.Components.Count > 0)
                .ToList();

            var roles = await RoleCountsAsync(db, ct);

            return Results.Ok(new PermissionCatalogueDto(modules.Sum(m => m.Components.Count), modules, roles));
        })
        .WithName("GetPermissionCatalogue");

        admin.MapGet("/role/{role}", async (string role, AppDbContext db, CancellationToken ct) =>
        {
            var roleName = await MatchRoleAsync(db, role, ct);
            if (roleName is null) return ApiResults.NotFound($"Role '{role}' was not found.");

            var rows = await db.ComponentPermissions.AsNoTracking()
                .Where(p => p.RoleName == roleName).ToListAsync(ct);

            var components = ComponentRegistry.All.Select(c =>
            {
                var row = rows.FirstOrDefault(r => string.Equals(r.ComponentKey, c.Key, StringComparison.OrdinalIgnoreCase));
                return new PermissionComponentDto(c.Key, c.ModuleKey, c.Label, c.Description,
                    row?.IsVisible ?? ComponentRegistry.DefaultVisible(c.Key, c.ModuleKey, [roleName]),
                    row is null ? "default" : "role", null);
            }).ToList();

            var counts = new PermissionCountsDto(components.Count(c => c.Visible), components.Count, rows.Count, null);
            return Results.Ok(new RolePermissionsDto(roleName, components, counts));
        })
        .WithName("GetRolePermissions");

        admin.MapGet("/user/{userId:guid}", async (Guid userId, AppDbContext db, CancellationToken ct) =>
        {
            var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
            if (user is null) return ApiResults.NotFound("User not found.");

            var roles = await RolesOfAsync(db, userId, ct);
            var winningRole = WinningRole(roles);
            var userRows = await db.ComponentPermissions.AsNoTracking()
                .Where(p => p.UserId == userId).ToListAsync(ct);
            var roleRows = winningRole is null
                ? new List<ComponentPermission>()
                : await db.ComponentPermissions.AsNoTracking()
                    .Where(p => p.RoleName == winningRole).ToListAsync(ct);

            var components = ComponentRegistry.All.Select(c =>
            {
                var own = userRows.FirstOrDefault(r => string.Equals(r.ComponentKey, c.Key, StringComparison.OrdinalIgnoreCase));
                if (own is not null)
                    return new PermissionComponentDto(c.Key, c.ModuleKey, c.Label, c.Description, own.IsVisible, "user", null);

                var byRole = roleRows.FirstOrDefault(r => string.Equals(r.ComponentKey, c.Key, StringComparison.OrdinalIgnoreCase));
                if (byRole is not null)
                    return new PermissionComponentDto(c.Key, c.ModuleKey, c.Label, c.Description, byRole.IsVisible, "role", winningRole);

                return new PermissionComponentDto(c.Key, c.ModuleKey, c.Label, c.Description,
                    ComponentRegistry.DefaultVisible(c.Key, c.ModuleKey, roles), "default", null);
            }).ToList();

            var counts = new PermissionCountsDto(components.Count(c => c.Visible), components.Count, null, userRows.Count);
            // One order everywhere in this payload: the role that won comes first, in both the top level list and
            // the person's own record, so the summary line and the per-row tags cannot contradict each other.
            var ordered = OrderedRoles(roles);
            var userDto = new PermissionUserDto(user.Id, user.FullName, user.Email ?? string.Empty, ordered);
            return Results.Ok(new UserPermissionsDto(userDto, winningRole, ordered, components, counts));
        })
        .WithName("GetUserPermissions");

        // One component, one subject, one route per subject, so a request can never carry both.
        admin.MapPut("/role/{role}/{componentKey}", async (string role, string componentKey, SwitchRequest request,
            AppDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
        {
            var roleName = await MatchRoleAsync(db, role, ct);
            if (roleName is null) return ApiResults.NotFound($"Role '{role}' was not found.");
            if (!ComponentRegistry.Exists(componentKey)) return UnknownComponent(componentKey);
            if (await PlatformGrantGuard.DenyAsync(db, principal, componentKey, ct) is { } denied) return denied;
            if (RefuseLockout(componentKey, roleName, request.IsVisible) is { } locked) return locked;

            var row = await UpsertAsync(db, ComponentRegistry.Canonical(componentKey), roleName, null, request.IsVisible, Actor(principal), ct);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new PermissionWriteDto(ToRow(row), await CountsForRoleAsync(db, roleName, ct)));
        })
        .WithName("SetRoleComponent");

        admin.MapPut("/user/{userId:guid}/{componentKey}", async (Guid userId, string componentKey, SwitchRequest request,
            AppDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
        {
            if (!await db.Users.AnyAsync(u => u.Id == userId, ct)) return ApiResults.NotFound("User not found.");
            if (!ComponentRegistry.Exists(componentKey)) return UnknownComponent(componentKey);
            if (await PlatformGrantGuard.DenyAsync(db, principal, componentKey, ct) is { } denied) return denied;
            if (await RefuseOwnerSwitchAsync(db, userId, request.IsVisible, ct) is { } owner) return owner;

            var row = await UpsertAsync(db, ComponentRegistry.Canonical(componentKey), null, userId, request.IsVisible, Actor(principal), ct);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new PermissionWriteDto(ToRow(row), await CountsForUserAsync(db, userId, ct)));
        })
        .WithName("SetUserComponent");

        admin.MapDelete("/role/{role}/{componentKey}", async (string role, string componentKey, AppDbContext db,
            ClaimsPrincipal principal, CancellationToken ct) =>
        {
            var roleName = await MatchRoleAsync(db, role, ct);
            if (roleName is null) return ApiResults.NotFound($"Role '{role}' was not found.");
            if (!ComponentRegistry.Exists(componentKey)) return UnknownComponent(componentKey);
            if (await PlatformGrantGuard.DenyAsync(db, principal, componentKey, ct) is { } denied) return denied;

            var key = ComponentRegistry.Canonical(componentKey);
            var row = await db.ComponentPermissions.FirstOrDefaultAsync(p => p.RoleName == roleName && p.ComponentKey == key, ct);
            if (row is not null)
            {
                db.ComponentPermissions.Remove(row);
                await db.SaveChangesAsync(ct);
            }
            return Results.NoContent();
        })
        .WithName("DeleteRoleComponent");

        admin.MapDelete("/user/{userId:guid}/{componentKey}", async (Guid userId, string componentKey, AppDbContext db,
            ClaimsPrincipal principal, CancellationToken ct) =>
        {
            if (!await db.Users.AnyAsync(u => u.Id == userId, ct)) return ApiResults.NotFound("User not found.");
            if (!ComponentRegistry.Exists(componentKey)) return UnknownComponent(componentKey);
            if (await PlatformGrantGuard.DenyAsync(db, principal, componentKey, ct) is { } denied) return denied;

            var key = ComponentRegistry.Canonical(componentKey);
            var row = await db.ComponentPermissions.FirstOrDefaultAsync(p => p.UserId == userId && p.ComponentKey == key, ct);
            if (row is not null)
            {
                db.ComponentPermissions.Remove(row);
                await db.SaveChangesAsync(ct);
            }
            return Results.NoContent();
        })
        .WithName("DeleteUserComponent");

        // Module master switches: one transaction, every component in the module, the new counts back.
        admin.MapPut("/role/{role}/module/{moduleKey}", async (string role, string moduleKey, SwitchRequest request,
            AppDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
        {
            var roleName = await MatchRoleAsync(db, role, ct);
            if (roleName is null) return ApiResults.NotFound($"Role '{role}' was not found.");
            var module = ComponentRegistry.Module(moduleKey);
            if (module is null) return ApiResults.NotFound($"Module '{moduleKey}' was not found.");
            if (await PlatformGrantGuard.DenyAsync(db, principal, ComponentRegistry.InModule(module.Key).Select(c => c.Key), ct) is { } denied) return denied;
            if (ComponentRegistry.InModule(module.Key).Any(c => RefuseLockout(c.Key, roleName, request.IsVisible) is not null))
                return ApiResults.BadRequest("A module cannot be switched off for the workspace owner: there is nobody above them in the workspace to switch it back on.");

            var changed = await SwitchModuleAsync(db, module.Key, roleName, null, request.IsVisible, Actor(principal), ct);
            return Results.Ok(new ModuleSwitchResult(changed, await CountsForRoleAsync(db, roleName, ct)));
        })
        .WithName("SetRoleModule");

        admin.MapPut("/user/{userId:guid}/module/{moduleKey}", async (Guid userId, string moduleKey, SwitchRequest request,
            AppDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
        {
            if (!await db.Users.AnyAsync(u => u.Id == userId, ct)) return ApiResults.NotFound("User not found.");
            var module = ComponentRegistry.Module(moduleKey);
            if (module is null) return ApiResults.NotFound($"Module '{moduleKey}' was not found.");
            if (await PlatformGrantGuard.DenyAsync(db, principal, ComponentRegistry.InModule(module.Key).Select(c => c.Key), ct) is { } denied) return denied;
            if (await RefuseOwnerSwitchAsync(db, userId, request.IsVisible, ct) is { } owner) return owner;

            var changed = await SwitchModuleAsync(db, module.Key, null, userId, request.IsVisible, Actor(principal), ct);
            return Results.Ok(new ModuleSwitchResult(changed, await CountsForUserAsync(db, userId, ct)));
        })
        .WithName("SetUserModule");

        // Reset: every override for a person, or every override in one module for that person.
        admin.MapDelete("/user/{userId:guid}/overrides", async (Guid userId, AppDbContext db, ClaimsPrincipal principal,
            CancellationToken ct) =>
        {
            if (!await db.Users.AnyAsync(u => u.Id == userId, ct)) return ApiResults.NotFound("User not found.");
            if (await PlatformGrantGuard.DenyAsync(db, principal, ComponentRegistry.InModule(ComponentRegistry.PlatformModule).Select(c => c.Key), ct) is { } denied) return denied;
            var rows = await db.ComponentPermissions.Where(p => p.UserId == userId).ToListAsync(ct);
            if (rows.Count > 0)
            {
                db.ComponentPermissions.RemoveRange(rows);
                await db.SaveChangesAsync(ct);
            }
            return Results.NoContent();
        })
        .WithName("ResetUserOverrides");

        admin.MapDelete("/user/{userId:guid}/overrides/{moduleKey}", async (Guid userId, string moduleKey, AppDbContext db,
            ClaimsPrincipal principal, CancellationToken ct) =>
        {
            if (!await db.Users.AnyAsync(u => u.Id == userId, ct)) return ApiResults.NotFound("User not found.");
            var module = ComponentRegistry.Module(moduleKey);
            if (module is null) return ApiResults.NotFound($"Module '{moduleKey}' was not found.");
            if (await PlatformGrantGuard.DenyAsync(db, principal, ComponentRegistry.InModule(module.Key).Select(c => c.Key), ct) is { } denied) return denied;

            var keys = ComponentRegistry.All.Where(c => c.ModuleKey == module.Key).Select(c => c.Key).ToList();
            var rows = await db.ComponentPermissions
                .Where(p => p.UserId == userId && keys.Contains(p.ComponentKey)).ToListAsync(ct);
            if (rows.Count > 0)
            {
                db.ComponentPermissions.RemoveRange(rows);
                await db.SaveChangesAsync(ct);
            }
            return Results.NoContent();
        })
        .WithName("ResetUserModuleOverrides");

        return app;
    }

    private static IResult UnknownComponent(string componentKey) => Results.Problem(
        title: "Unknown component",
        detail: $"'{componentKey}' is not a component in the registry.",
        statusCode: StatusCodes.Status422UnprocessableEntity);

    /// <summary>
    /// The workspace owner is not switchable. A workspace has one Admin, who creates the managers and decides what
    /// each of them may see; there is nobody above them inside the workspace, so no component can be taken away from
    /// that role or from that person. Every other switch is theirs to make and theirs to undo.
    /// </summary>
    private static IResult? RefuseLockout(string componentKey, string? roleName, bool isVisible)
    {
        if (isVisible) return null;
        if (!string.Equals(roleName, Features.Tenancy.WorkspaceOwner.Role, StringComparison.OrdinalIgnoreCase)) return null;
        return ApiResults.BadRequest(
            $"'{componentKey}' cannot be switched off for the workspace owner. A workspace has one Admin and nobody above them to switch it back on.");
    }

    /// <summary>The same rule, reached from the person's side rather than the role's.</summary>
    private static async Task<IResult?> RefuseOwnerSwitchAsync(AppDbContext db, Guid userId, bool isVisible, CancellationToken ct)
    {
        if (isVisible) return null;
        if (!await Features.Tenancy.WorkspaceOwner.IsAsync(db, userId, ct)) return null;
        return ApiResults.BadRequest(
            "This person is the workspace owner. A component cannot be switched off for them: there is nobody above them in the workspace.");
    }

    private static Guid? Actor(ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private static PermissionRowDto ToRow(ComponentPermission row) =>
        new(row.Id, row.ComponentKey, row.RoleName, row.UserId, row.IsVisible, row.UpdatedAt, row.UpdatedByUserId);

    private static async Task<ComponentPermission> UpsertAsync(AppDbContext db, string componentKey, string? roleName,
        Guid? userId, bool isVisible, Guid? actorId, CancellationToken ct)
    {
        var row = await db.ComponentPermissions.FirstOrDefaultAsync(p => p.ComponentKey == componentKey
            && p.RoleName == roleName && p.UserId == userId, ct);
        if (row is null)
        {
            row = new ComponentPermission
            {
                ComponentKey = componentKey,
                RoleName = roleName,
                UserId = userId,
                IsVisible = isVisible,
                UpdatedByUserId = actorId
            };
            db.ComponentPermissions.Add(row);
        }
        else
        {
            row.IsVisible = isVisible;
            row.UpdatedAt = DateTimeOffset.UtcNow;
            row.UpdatedByUserId = actorId;
        }
        return row;
    }

    private static async Task<int> SwitchModuleAsync(AppDbContext db, string moduleKey, string? roleName, Guid? userId,
        bool isVisible, Guid? actorId, CancellationToken ct)
    {
        var keys = ComponentRegistry.All.Where(c => c.ModuleKey == moduleKey).Select(c => c.Key).ToList();
        var existing = await db.ComponentPermissions
            .Where(p => p.RoleName == roleName && p.UserId == userId && keys.Contains(p.ComponentKey))
            .ToListAsync(ct);

        var changed = 0;
        foreach (var key in keys)
        {
            var row = existing.FirstOrDefault(r => r.ComponentKey == key);
            if (row is null)
            {
                db.ComponentPermissions.Add(new ComponentPermission
                {
                    ComponentKey = key,
                    RoleName = roleName,
                    UserId = userId,
                    IsVisible = isVisible,
                    UpdatedByUserId = actorId
                });
                changed++;
            }
            else if (row.IsVisible != isVisible)
            {
                row.IsVisible = isVisible;
                row.UpdatedAt = DateTimeOffset.UtcNow;
                row.UpdatedByUserId = actorId;
                changed++;
            }
        }

        // One SaveChanges is one transaction: the module switches as a whole or not at all.
        await db.SaveChangesAsync(ct);
        return changed;
    }

    private static async Task<PermissionCountsDto> CountsForRoleAsync(AppDbContext db, string roleName, CancellationToken ct)
    {
        var rows = await db.ComponentPermissions.AsNoTracking().Where(p => p.RoleName == roleName).ToListAsync(ct);
        var on = ComponentRegistry.All.Count(c =>
        {
            var row = rows.FirstOrDefault(r => string.Equals(r.ComponentKey, c.Key, StringComparison.OrdinalIgnoreCase));
            return row?.IsVisible ?? ComponentRegistry.DefaultVisible(c.Key, c.ModuleKey, [roleName]);
        });
        return new PermissionCountsDto(on, ComponentRegistry.All.Count, rows.Count, null);
    }

    private static async Task<PermissionCountsDto> CountsForUserAsync(AppDbContext db, Guid userId, CancellationToken ct)
    {
        var roles = await RolesOfAsync(db, userId, ct);
        var winningRole = WinningRole(roles);
        var userRows = await db.ComponentPermissions.AsNoTracking().Where(p => p.UserId == userId).ToListAsync(ct);
        var roleRows = winningRole is null
            ? new List<ComponentPermission>()
            : await db.ComponentPermissions.AsNoTracking().Where(p => p.RoleName == winningRole).ToListAsync(ct);

        var on = ComponentRegistry.All.Count(c =>
        {
            var own = userRows.FirstOrDefault(r => string.Equals(r.ComponentKey, c.Key, StringComparison.OrdinalIgnoreCase));
            if (own is not null) return own.IsVisible;
            var byRole = roleRows.FirstOrDefault(r => string.Equals(r.ComponentKey, c.Key, StringComparison.OrdinalIgnoreCase));
            return byRole?.IsVisible ?? ComponentRegistry.DefaultVisible(c.Key, c.ModuleKey, roles);
        });
        return new PermissionCountsDto(on, ComponentRegistry.All.Count, null, userRows.Count);
    }

    private static async Task<List<string>> RolesOfAsync(AppDbContext db, Guid userId, CancellationToken ct) =>
        await (from userRole in db.UserRoles
               join role in db.Roles on userRole.RoleId equals role.Id
               where userRole.UserId == userId && role.Name != null
               select role.Name!).ToListAsync(ct);

    /// <summary>The stated order a person's several roles resolve in. First match wins, and the response says which.</summary>
    private static string? WinningRole(IReadOnlyList<string> roles) =>
        RuleSet.Roles.FirstOrDefault(r => roles.Contains(r, StringComparer.OrdinalIgnoreCase))
        ?? roles.FirstOrDefault();

    /// <summary>
    /// Every role the person holds, in the order the resolver applies them, so the first entry is the role that
    /// won. One definition, in RuleSet, shared with the auth payloads so the two can never disagree.
    /// </summary>
    private static IReadOnlyList<string> OrderedRoles(IReadOnlyList<string> roles) => RuleSet.Ordered(roles);

    private static async Task<List<CatalogueRoleDto>> RoleCountsAsync(AppDbContext db, CancellationToken ct)
    {
        var counts = await (from userRole in db.UserRoles
                            join role in db.Roles on userRole.RoleId equals role.Id
                            join user in db.Users on userRole.UserId equals user.Id
                            where role.Name != null
                            select role.Name!)
            .GroupBy(name => name)
            .Select(g => new { Name = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        var known = await db.Roles.Select(r => r.Name!).ToListAsync(ct);
        return known
            .OrderBy(name => Array.IndexOf(RuleSet.Roles, name) is var i && i >= 0 ? i : int.MaxValue)
            .ThenBy(name => name)
            .Select(name => new CatalogueRoleDto(name, counts.FirstOrDefault(c => c.Name == name)?.Count ?? 0, RoleLabels.Of(name)))
            .ToList();
    }

    /// <summary>Accepts the role name in any casing, and returns the name as the identity table stores it.</summary>
    private static async Task<string?> MatchRoleAsync(AppDbContext db, string role, CancellationToken ct)
    {
        var name = role.Trim();
        var names = await db.Roles.Select(r => r.Name!).ToListAsync(ct);
        return names.FirstOrDefault(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
    }
}
