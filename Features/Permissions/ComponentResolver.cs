using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Permissions;

/// <summary>What one component resolves to for one person: the answer, the layer that gave it, and which role.</summary>
public sealed record ResolvedComponent(string Key, bool Visible, string Source, string? InheritedFrom);

/// <summary>
/// The one place a component's value is decided: the person's own row, then the rows of their roles in the stated
/// order, then the registry's default for that module. Everything that asks "may this person see this" goes
/// through here, so the screen, the navigation and the API guard cannot answer differently.
/// </summary>
public static class ComponentResolver
{
    public static async Task<IReadOnlyDictionary<string, ResolvedComponent>> ResolveAsync(AppDbContext db, Guid? userId,
        IReadOnlyList<string> roles, CancellationToken ct)
    {
        var overrides = await db.ComponentPermissions.AsNoTracking().ToListAsync(ct);
        var ordered = RuleSet.Ordered(roles);
        var result = new Dictionary<string, ResolvedComponent>(StringComparer.OrdinalIgnoreCase);

        foreach (var component in ComponentRegistry.All)
        {
            var own = userId is null
                ? null
                : overrides.Where(o => o.UserId == userId &&
                                       string.Equals(o.ComponentKey, component.Key, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(o => o.UpdatedAt).FirstOrDefault();
            if (own is not null)
            {
                result[component.Key] = new ResolvedComponent(component.Key, own.IsVisible, "user", null);
                continue;
            }

            // The role layer follows the same order the person's roles are reported in, so the tag on a row and the
            // role named in the summary are the same role.
            string? inherited = null;
            ComponentPermission? byRole = null;
            foreach (var role in ordered)
            {
                byRole = overrides.FirstOrDefault(o => string.Equals(o.RoleName, role, StringComparison.OrdinalIgnoreCase) &&
                                                       string.Equals(o.ComponentKey, component.Key, StringComparison.OrdinalIgnoreCase));
                if (byRole is not null)
                {
                    inherited = role;
                    break;
                }
            }
            if (byRole is not null)
            {
                result[component.Key] = new ResolvedComponent(component.Key, byRole.IsVisible, "role", inherited);
                continue;
            }

            result[component.Key] = new ResolvedComponent(component.Key,
                ComponentRegistry.DefaultVisible(component.Key, component.ModuleKey, ordered), "default", null);
        }

        return result;
    }

    /// <summary>True when this person may use the component: the guard every console route asks.</summary>
    public static async Task<bool> HoldsAsync(AppDbContext db, Guid? userId, IReadOnlyList<string> roles, string key,
        CancellationToken ct)
    {
        var resolved = await ResolveAsync(db, userId, roles, ct);
        return resolved.TryGetValue(key, out var component) && component.Visible;
    }
}
