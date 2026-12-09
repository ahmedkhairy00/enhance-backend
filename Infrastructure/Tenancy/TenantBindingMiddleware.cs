using Enhance.Api.Data;
using Enhance.Api.Features.Auth;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace Enhance.Api.Infrastructure.Tenancy;

/// <summary>
/// Keeps a signed in person inside the workspace their token was signed for.
///
/// The tenant of a request is resolved before authentication, from the host (and, for anonymous callers only,
/// from the X-Tenant header). Without this check the role in the token and the workspace in the request are two
/// unrelated facts, and a header alone would move an admin from one workspace's data to another's. Every
/// tenant-owned query is filtered, so the filter was never the weak part: the question this answers is which
/// workspace the request is allowed to be filtered to.
///
/// A token signed before the claim existed still works: the person's own record is looked up through the same
/// filtered set, which finds them only in their own workspace.
/// </summary>
public sealed class TenantBindingMiddleware
{
    private readonly RequestDelegate _next;

    public TenantBindingMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context, ITenantContext tenant, AppDbContext db,
        ILogger<TenantBindingMiddleware> log)
    {
        if (context.User.Identity?.IsAuthenticated != true || !tenant.IsResolved)
        {
            await _next(context);
            return;
        }

        var claim = context.User.FindFirst(TokenService.TenantClaim)?.Value;
        if (Guid.TryParse(claim, out var claimed))
        {
            if (claimed != tenant.TenantId)
            {
                await RejectAsync(context, log, "this token was signed for another workspace");
                return;
            }
        }
        else if (Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        {
            var known = await db.Users.AsNoTracking().AnyAsync(u => u.Id == userId, context.RequestAborted);
            if (!known)
            {
                await RejectAsync(context, log, "this account is not in this workspace");
                return;
            }
        }
        else
        {
            await RejectAsync(context, log, "this token names no person");
            return;
        }

        await _next(context);
    }

    private static async Task RejectAsync(HttpContext context, ILogger log, string reason)
    {
        log.LogWarning("Refused a signed in request to workspace {Slug}: {Reason}", context.Items["tenant"], reason);
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(new
        {
            type = "https://httpstatuses.io/403",
            title = "Forbidden",
            detail = $"This account cannot be used here: {reason}.",
            status = 403
        });
    }
}
