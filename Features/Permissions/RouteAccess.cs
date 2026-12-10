using Enhance.Api.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using System.Security.Claims;

namespace Enhance.Api.Features.Permissions;

/// <summary>
/// One route as this person may reach it. <paramref name="Because"/> names the layer that decided: "allowed",
/// "role" when a route policy refuses them, "component" when the screen is switched off for them, "sign-in" when
/// there is no token at all.
/// </summary>
public sealed record RouteAccessDto(string Method, string Path, string? Policy, string? Component, bool Allowed,
    string Because);

/// <summary>
/// The answer /api/permissions/me gives for "what may this person read": every non-public route, decided by asking
/// the authorization service the same policy the route itself carries and by reading the component the guard
/// declares. Nothing here holds a second copy of the role map, so a route whose policy changes changes this answer
/// with it.
/// </summary>
public static class RouteAccess
{
    public static async Task<IReadOnlyList<RouteAccessDto>> ForAsync(HttpContext http, ClaimsPrincipal principal,
        AppDbContext db, IAuthorizationService authorization, CancellationToken ct)
    {
        Guid? userId = Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
        var roles = principal.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList();
        var components = await ComponentResolver.ResolveAsync(db, userId, roles, ct);
        var signedIn = principal.Identity?.IsAuthenticated == true;

        var rows = new List<RouteAccessDto>();
        var endpoints = http.RequestServices.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();

        foreach (var endpoint in endpoints)
        {
            var path = "/" + (endpoint.RoutePattern.RawText ?? string.Empty).Trim('/');
            if (!path.StartsWith("/api", StringComparison.OrdinalIgnoreCase)) continue;

            // A public route is not part of what this person may reach; everyone may reach it.
            if (endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null) continue;

            var policies = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>()
                .Select(a => a.Policy)
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var component = endpoint.Metadata.GetMetadata<RequiresComponentAttribute>()?.Key;

            var allowed = signedIn;
            var because = signedIn ? "allowed" : "sign-in";

            foreach (var policy in policies)
            {
                if (!allowed) break;
                var decision = await authorization.AuthorizeAsync(principal, policy);
                if (decision.Succeeded) continue;
                allowed = false;
                because = "role";
            }

            if (allowed && component is not null &&
                (!components.TryGetValue(component, out var state) || !state.Visible))
            {
                allowed = false;
                because = "component";
            }

            var methods = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods;
            if (methods is null || methods.Count == 0)
            {
                rows.Add(new RouteAccessDto("*", path, policies.LastOrDefault(), component, allowed, because));
                continue;
            }
            foreach (var method in methods)
                rows.Add(new RouteAccessDto(method, path, policies.LastOrDefault(), component, allowed, because));
        }

        return rows
            .OrderBy(r => r.Path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Method, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
