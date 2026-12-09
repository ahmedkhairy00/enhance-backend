using System.Net;
using Enhance.Api.Domain;

namespace Enhance.Api.Infrastructure.Tenancy;

public sealed class TenantResolutionMiddleware
{
    public const string HeaderName = "X-Tenant";

    /// <summary>
    /// Endpoints that must answer before any tenant exists. Health is the liveness probe a deployment is
    /// checked with, and signup is how the first workspace is created, so both have to be reachable on a
    /// database that has no tenant yet. Nothing else is exempt: with no tenant context the entity query
    /// filters widen to every tenant, so an exempt endpoint must not read tenant-scoped data.
    /// </summary>
    private static readonly PathString[] TenantFreePaths =
    {
        "/api/health",
        "/api/auth/signup",
        "/api/public/unsubscribe",
        // The trial offer is the same for every workspace: it reads the plan catalogue, which is platform level and
        // carries no TenantId, plus two configuration values. A landing page has to be able to show the terms of a
        // trial before any workspace exists, so this answers with no tenant context and reads nothing that has one.
        "/api/public/trial",
        // Signing in is how a person finds their workspace, so it cannot require one up front. The login handler
        // resolves the workspace from the account and sets it on the context before it reads anything else, so
        // this route is unbound only for the instant before the email has been read.
        "/api/auth/login"
    };

    private readonly RequestDelegate _next;
    private readonly ILogger<TenantResolutionMiddleware> _log;

    public TenantResolutionMiddleware(RequestDelegate next, ILogger<TenantResolutionMiddleware> log)
    {
        _next = next;
        _log = log;
    }

    public async Task InvokeAsync(HttpContext context, ITenantContext tenantContext, TenantStore tenants, IConfiguration config)
    {
        foreach (var path in TenantFreePaths)
        {
            if (context.Request.Path.StartsWithSegments(path))
            {
                await _next(context);
                return;
            }
        }

        // The header is a convenience for anonymous callers only, such as a preview or a static host that has
        // no domain of its own yet. A signed in request is bound to the workspace its token was signed for, so
        // the header is ignored there and the host decides; the binding middleware then refuses a mismatch.
        var signedIn = context.Request.Headers.Authorization.ToString()
            .StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase);

        var candidate = signedIn ? null : context.Request.Headers[HeaderName].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(candidate)) candidate = ResolveFromHost(context.Request.Host.Host);

        Tenant? tenant = null;
        if (!string.IsNullOrWhiteSpace(candidate))
        {
            tenant = await tenants.FindAsync(candidate, context.RequestAborted);
            if (tenant is null)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                await context.Response.WriteAsJsonAsync(new
                {
                    type = "https://httpstatuses.io/404",
                    title = "Unknown tenant",
                    detail = $"No active tenant matches '{candidate}'.",
                    status = 404
                });
                return;
            }
        }

        tenant ??= await tenants.GetDefaultAsync(context.RequestAborted);
        if (tenant is null)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            await context.Response.WriteAsJsonAsync(new
            {
                type = "https://httpstatuses.io/503",
                title = "Tenant not configured",
                detail = "No active tenant exists and Tenancy:DefaultSlug did not match one.",
                status = 503
            });
            return;
        }

        tenantContext.Set(tenant);
        context.Items["tenant"] = tenant.Slug;
        context.Response.Headers["X-Tenant"] = tenant.Slug;

        _log.LogDebug("Tenant resolved: {Slug} (dedicated db: {Dedicated})", tenant.Slug, tenant.ConnectionString is not null);
        await _next(context);
    }

    private static string? ResolveFromHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host) || IPAddress.TryParse(host, out _)) return null;
        var labels = host.Split('.');
        if (labels.Length < 3) return null;
        var first = labels[0].ToLowerInvariant();
        return first is "www" or "api" or "app" ? null : first;
    }
}
