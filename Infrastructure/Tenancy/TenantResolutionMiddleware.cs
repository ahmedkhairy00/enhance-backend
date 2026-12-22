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
        // Which build this host is running. It reads the assembly's own attributes and nothing else - no table, no
        // setting - so it is safe with no tenant bound, and it is most needed exactly when a workspace is not there to
        // name: a fresh publish, before the seeder has run, or a deployment whose default slug is wrong.
        "/api/build",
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
        "/api/auth/login",
        // An owner belongs to no workspace: his routes name none, his token carries no tenant claim, and the owner
        // context is filled from that token alone. Resolving a workspace here would answer "unknown tenant" to the one
        // person the model says has none.
        "/api/owner",
        // Getting back in is the same shape as getting in: an email link cannot name a workspace, so the three reset
        // routes start with none. Each one takes the workspace from the token's own row before it reads anything.
        "/api/auth/password/request",
        "/api/auth/password/reset",
        "/api/auth/password/code",
        // The link the operator's provisioning sends: the person setting their first password is not signed in yet and
        // the link names no workspace, so the row is what names it.
        "/api/auth/password/set",
        // Creating the first platform owner. The one deployment that needs this route has no owner and, on a fresh
        // install, no workspace either: there is no host that resolves to a tenant and no slug to put in the header,
        // so requiring one would answer "no workspace was named" exactly where the route is supposed to work. It
        // reads users with no tenant bound on purpose, because "does any platform owner exist" is a question about
        // every workspace at once, and it writes the workspace its new owner needs rather than reading one.
        "/api/setup/first-owner"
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

        // A signed in request is not resolved here at all. Its token names the workspace, so the binding
        // middleware sets it after authentication has run, and neither the host nor the header can take part in
        // choosing it. One deployment on one address can then serve every workspace: the address stops mattering
        // the moment there is a token.
        var signedIn = context.Request.Headers.Authorization.ToString()
            .StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase);
        if (signedIn)
        {
            await _next(context);
            return;
        }

        if (!await ResolveAnonymousAsync(context, tenantContext, tenants)) return;

        await _next(context);
    }

    /// <summary>
    /// Choose the workspace for a caller who has no token to speak for them: the X-Tenant header first, then the
    /// address. Answers false when it has already answered the caller (an unknown workspace, or none named at all).
    ///
    /// This is public because a request that carries a token which does not authenticate is anonymous in the end, and
    /// the binding middleware runs after authentication and is the only place that knows it. Skipping resolution on
    /// the header alone left such a request with no workspace at all, and a public read answered 500.
    /// </summary>
    public static async Task<bool> ResolveAnonymousAsync(HttpContext context, ITenantContext tenantContext, TenantStore tenants)
    {
        // For anonymous callers the header names the workspace, such as a preview or a single address that serves
        // several public sites. A read may also take its workspace from the address: reading the site the address
        // answers for is what a visitor's browser does, and getting that wrong shows the wrong page, not the wrong
        // row. A write may not. The address is whatever a proxy, a preview host or the deployment's own name
        // resolves to, and letting it choose the workspace for a write is how a stranger's form submission lands in
        // whichever workspace the deployment happens to answer for - silently, with the caller naming none. So a
        // write names its workspace in the header or it is refused, and the refusal says which of the two it wants.
        var header = context.Request.Headers[HeaderName].FirstOrDefault();
        var write = IsWrite(context.Request.Method);
        var candidate = string.IsNullOrWhiteSpace(header) ? null : header;
        var refusedForBeingAWriteless = false;
        if (candidate is null)
        {
            if (write)
            {
                refusedForBeingAWriteless = true;
            }
            else
            {
                candidate = ResolveFromHost(context.Request.Host.Host);
            }
        }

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
                return false;
            }
        }

        // Nothing named a workspace: no X-Tenant header, and the address names none either - an IP, a bare host name,
        // or a proxy that forwards its own name. Answering with the deployment's default workspace would let any
        // caller read whichever workspace that happens to be by simply leaving the header off, so the request stops
        // here. Naming a workspace is never hidden from a caller: the address and the header are both honoured above,
        // and a signed-in request carries its workspace in the token.
        if (tenant is null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            await context.Response.WriteAsJsonAsync(new
            {
                type = "https://httpstatuses.io/404",
                title = "Unknown tenant",
                detail = refusedForBeingAWriteless
                    ? "A write must name its workspace. Send the X-Tenant header with the workspace's slug; the address does not choose one for a write."
                    : "No workspace was named. Call the workspace's own address, or send the X-Tenant header with its slug.",
                status = 404
            });
            return false;
        }

        tenantContext.Set(tenant);
        context.Items["tenant"] = tenant.Slug;
        context.Response.Headers["X-Tenant"] = tenant.Slug;
        return true;
    }

    /// <summary>
    /// Whether this method asks the workspace to change something. Reading is any method that is not one of these,
    /// which keeps a new verb on the read side by default rather than letting it write into a workspace the address
    /// chose.
    /// </summary>
    private static bool IsWrite(string method) =>
        HttpMethods.IsPost(method) || HttpMethods.IsPut(method) ||
        HttpMethods.IsPatch(method) || HttpMethods.IsDelete(method);

    private static string? ResolveFromHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host) || IPAddress.TryParse(host, out _)) return null;
        var labels = host.Split('.');
        if (labels.Length < 3) return null;
        var first = labels[0].ToLowerInvariant();
        return first is "www" or "api" or "app" ? null : first;
    }
}
