using Enhance.Api.Data;
using Enhance.Api.Infrastructure.Configuration;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Tenancy;

/// <summary>
/// A workspace has one Admin, and that person is its owner. The Admin creates the managers and decides what each of
/// them may see; there is nobody above them inside the workspace, so nobody inside it may switch them off, demote
/// them or add a second one.
///
/// This is enforced here rather than by a database constraint on purpose: the rule arrived after workspaces already
/// existed, and a unique constraint would fail on deploy for any workspace that already had two. scripts/
/// workspace-admins.sql finds those, and a repair is a decision for the owner of the platform, not a migration.
/// </summary>
public static class WorkspaceOwner
{
    public const string Role = "Admin";

    /// <summary>
    /// Changing the Admin of a workspace is a platform operation and nothing else: a tenant Admin cannot hand the
    /// role on, demote themselves, or be demoted by anybody inside the workspace. This is the one method that moves
    /// the role, it is called only from the platform console, and it moves it in one transaction so there is never a
    /// moment with two Admins or none.
    /// </summary>
    public static async Task<string?> ReplaceAsync(AppDbContext db, Guid tenantId, Guid newAdminUserId, string previousRole, CancellationToken ct = default)
    {
        var roles = await db.Roles.Where(r => r.Name == Role || r.Name == previousRole)
            .Select(r => new { r.Id, r.Name }).ToListAsync(ct);
        var adminRoleId = roles.FirstOrDefault(r => r.Name == Role)?.Id ?? Guid.Empty;
        var previousRoleId = roles.FirstOrDefault(r => r.Name == previousRole)?.Id ?? Guid.Empty;
        if (adminRoleId == Guid.Empty || previousRoleId == Guid.Empty) return $"Role '{previousRole}' is not a role in this product.";

        var target = await db.Users.IgnoreQueryFilters()
            .FirstOrDefaultAsync(u => u.Id == newAdminUserId && u.TenantId == tenantId && u.DeletedAt == null, ct);
        if (target is null) return "That person is not in this workspace.";
        if (!target.IsActive) return "That account is disabled; switch it back on before making it the Admin.";

        var admins = await (from ur in db.UserRoles
                            join u in db.Users.IgnoreQueryFilters() on ur.UserId equals u.Id
                            where u.TenantId == tenantId && ur.RoleId == adminRoleId
                            select ur).ToListAsync(ct);
        if (admins.Any(a => a.UserId == newAdminUserId)) return "That person is already the Admin of this workspace.";

        foreach (var admin in admins)
        {
            db.UserRoles.Remove(admin);
            if (!await db.UserRoles.AnyAsync(ur => ur.UserId == admin.UserId && ur.RoleId == previousRoleId, ct))
                db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = admin.UserId, RoleId = previousRoleId });
        }
        var demote = await db.UserRoles.FirstOrDefaultAsync(ur => ur.UserId == newAdminUserId && ur.RoleId == previousRoleId, ct);
        if (demote is not null) db.UserRoles.Remove(demote);
        db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = newAdminUserId, RoleId = adminRoleId });

        await db.SaveChangesAsync(ct);
        return null;
    }

    /// <summary>Every account in this workspace that holds Admin. Normal data has exactly one.</summary>
    public static async Task<List<Guid>> IdsAsync(AppDbContext db, CancellationToken ct = default) =>
        await (from ur in db.UserRoles
               join r in db.Roles on ur.RoleId equals r.Id
               join u in db.Users on ur.UserId equals u.Id
               where r.Name == Role
               select ur.UserId).ToListAsync(ct);

    public static async Task<bool> IsAsync(AppDbContext db, Guid userId, CancellationToken ct = default) =>
        await (from ur in db.UserRoles
               join r in db.Roles on ur.RoleId equals r.Id
               join u in db.Users on ur.UserId equals u.Id
               where ur.UserId == userId && r.Name == Role
               select ur).AnyAsync(ct);
}
