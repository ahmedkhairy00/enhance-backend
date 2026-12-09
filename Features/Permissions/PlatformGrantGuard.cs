using Enhance.Api.Common;
using Enhance.Api.Data;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace Enhance.Api.Features.Permissions;

/// <summary>
/// A console component can only be handed out by someone who holds it. That is the guard rail around the one
/// surface that reaches past a workspace: a workspace admin who has never been given the console cannot widen
/// anyone's reach into it, and a person who was given one component can pass that one on but not the others.
///
/// Revoking is guarded the same way. Taking the console away is as consequential as giving it.
/// </summary>
public static class PlatformGrantGuard
{
    public static async Task<IResult?> DenyAsync(AppDbContext db, ClaimsPrincipal principal,
        IEnumerable<string> componentKeys, CancellationToken ct)
    {
        var platformKeys = componentKeys.Where(ComponentRegistry.IsPlatform).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (platformKeys.Count == 0) return null;

        var userId = Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : (Guid?)null;
        var roles = principal.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList();
        var resolved = await ComponentResolver.ResolveAsync(db, userId, roles, ct);

        var missing = platformKeys
            .Where(key => !resolved.TryGetValue(key, out var component) || !component.Visible)
            .ToList();
        if (missing.Count == 0) return null;

        return Results.Problem(
            title: "Forbidden",
            detail: $"A console permission can only be granted by someone who holds it. You do not hold: {string.Join(", ", missing)}.",
            statusCode: StatusCodes.Status403Forbidden);
    }

    public static async Task<IResult?> DenyAsync(AppDbContext db, ClaimsPrincipal principal, string componentKey,
        CancellationToken ct) => await DenyAsync(db, principal, [componentKey], ct);
}
