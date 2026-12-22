using Enhance.Api.Data;
using Enhance.Api.Features.Auth;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace Enhance.Api.Infrastructure.Tenancy;

/// <summary>
/// Keeps a signed in person inside the workspace their token was signed for.
///
/// For an authenticated request the token is the only source of the workspace: the host is not consulted, and
/// X-Tenant is not consulted either, it may only confirm what the token already says. A header that names any other
/// workspace is refused rather than obeyed, so nothing a caller sends can move a signed in request into another
/// workspace's data. That is what lets one deployment serve every workspace on one address.
///
/// Anonymous requests are untouched: they have no token to speak for them, so the host (and, for them only, the
/// X-Tenant header) still chooses the workspace before this middleware runs.
///
/// A token signed before the tenant claim existed still works: the person's own record is looked up, unfiltered,
/// and the workspace is taken from it.
/// </summary>
public sealed class TenantBindingMiddleware
{
    private readonly RequestDelegate _next;

    public TenantBindingMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context, ITenantContext tenant, IOwnerContext owner, AppDbContext db,
        TenantStore tenants, ILogger<TenantBindingMiddleware> log)
    {
        if (context.User.Identity?.IsAuthenticated != true)
        {
            // A token that did not authenticate is an anonymous caller, and it is still a caller: the resolution
            // middleware skipped it because the header said Bearer, so the workspace is chosen here, exactly as it is
            // for a request with no header at all. Without this a public read answered 500 to anybody whose browser
            // still held an expired or foreign token - the site fell back to older copy and only they saw it.
            var carried = context.Request.Headers.Authorization.ToString()
                .StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase);
            if (carried && !await TenantResolutionMiddleware.ResolveAnonymousAsync(context, tenant, tenants)) return;
            await _next(context);
            return;
        }

        // An owner's token is not a workspace token. It names no workspace on purpose, because the person it names
        // works with several companies and belongs to none of them. Without this line the fallback below would look
        // his id up among the users and answer "this account is not in this workspace": the right answer for the
        // wrong reason, and one that would change the day an owner id matched a user id. Refused for what it is.
        if (context.User.HasClaim(c => c.Type == OwnerClaims.OwnerClaim))
        {
            // An owner's token names no workspace, so there is no workspace to bind and none is invented for it: the
            // owner context is filled from the claim the token was signed with, and the request goes on to the owner
            // routes. Company tables stay shut for it, because the owner-aware filters refuse to widen for a request
            // that carries an owner, which is the whole reason they exist.
            // Only the owner's own routes answer him. Anywhere else his token is refused exactly as before: a workspace
            // route asked for a workspace, and he belongs to none.
            if (!context.Request.Path.StartsWithSegments("/api/owner"))
            {
                await RejectAsync(context, log, "this token belongs to a unit owner, not to a workspace");
                return;
            }

            if (Guid.TryParse(context.User.FindFirstValue(OwnerClaims.OwnerClaim), out var ownerAccountId))
                owner.Set(ownerAccountId);
            await _next(context);
            return;
        }

        Guid workspaceId;
        var claim = context.User.FindFirst(TokenService.TenantClaim)?.Value;
        if (Guid.TryParse(claim, out var claimed))
        {
            workspaceId = claimed;
        }
        else if (Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        {
            var mine = await db.Users.IgnoreQueryFilters().AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => (Guid?)u.TenantId)
                .FirstOrDefaultAsync(context.RequestAborted);
            if (mine is null)
            {
                await RejectAsync(context, log, "this account is not in this workspace");
                return;
            }
            workspaceId = mine.Value;
        }
        else
        {
            await RejectAsync(context, log, "this token names no person");
            return;
        }

        var workspace = await db.Tenants.AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == workspaceId, context.RequestAborted);
        // A token signed before the workspace was removed still carries its id, so removal is checked here on every
        // signed in request: a deleted workspace is refused at the same door as a switched off one. It is checked
        // first because a removed workspace is also switched off, and "deleted" is the true reason.
        if (workspace?.DeletedAt is not null)
        {
            await RejectAsync(context, log, "this workspace has been deleted");
            return;
        }

        if (workspace is null || !workspace.IsActive)
        {
            await RejectAsync(context, log, "this workspace is switched off");
            return;
        }

        // A header may confirm the token's workspace and nothing else. This is the whole of the header's authority
        // on an authenticated request, which is why one address can serve every workspace.
        var named = context.Request.Headers[TenantResolutionMiddleware.HeaderName].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(named))
        {
            var asked = await tenants.FindAsync(named, context.RequestAborted);
            if (asked is null || asked.Id != workspace.Id)
            {
                await RejectAsync(context, log,
                    $"X-Tenant names '{named}', which is not the workspace this token was signed for");
                return;
            }
        }

        tenant.Set(workspace);
        context.Items["tenant"] = workspace.Slug;
        context.Response.Headers[TenantResolutionMiddleware.HeaderName] = workspace.Slug;

        await _next(context);
    }

    private static async Task RejectAsync(HttpContext context, ILogger log, string reason)
    {
        log.LogWarning("Refused a signed in request: {Reason}", reason);
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(new
        {
            type = "https://httpstatuses.io/403",
            title = "Forbidden",
            detail = $"This request cannot be used here: {reason}.",
            status = 403
        });
    }
}
