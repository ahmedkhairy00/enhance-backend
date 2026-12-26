using Enhance.Api.Data;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace Enhance.Api.Features.Permissions;

/// <summary>
/// The API half of a component switch. The catalogue hides a screen when a component is off; this makes the routes
/// behind that screen answer the same way, so switching a component off is a real refusal and not a hidden button.
///
/// The default is on for every module except the console, so an existing workspace behaves exactly as before until
/// someone deliberately switches something off.
/// </summary>
/// <summary>
/// The component a route answers to, as metadata rather than only as a filter. The guard below enforces it; this
/// is how /api/permissions/me can say which routes this person may reach without keeping a second list of routes
/// and components that could drift from the guard.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class RequiresComponentAttribute(string key) : Attribute
{
    public string Key { get; } = key;
}

public static class ComponentGuard
{
    /// <summary>The guard and its declaration in one call, so a route cannot carry one without the other.</summary>
    public static TBuilder RequireComponent<TBuilder>(this TBuilder builder, string componentKey, string? refusal = null)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.AddEndpointFilter(Require(componentKey, refusal));
        builder.WithMetadata(new RequiresComponentAttribute(componentKey));
        return builder;
    }

    /// <summary>
    /// The refusal a caller reads. It is a parameter rather than a constant because the same guard stands in two
    /// places with two different people to point at: a workspace screen is switched back on by a workspace admin,
    /// and a console screen is granted by the platform owner, who is not a workspace admin and cannot be reached
    /// through one. One filter, one declaration, two sentences - rather than a second copy of the guard that drifts.
    /// </summary>
    private static string DefaultRefusal(string componentKey) =>
        $"This screen is switched off for your account ('{componentKey}'). A workspace admin can switch it back on.";

    public static Func<EndpointFilterInvocationContext, EndpointFilterDelegate, ValueTask<object?>> Require(string componentKey, string? refusal = null) =>
        async (context, next) =>
        {
            var http = context.HttpContext;
            var db = http.RequestServices.GetRequiredService<AppDbContext>();
            var principal = http.User;
            var userId = Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : (Guid?)null;
            var roles = principal.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList();

            if (!await ComponentResolver.HoldsAsync(db, userId, roles, componentKey, http.RequestAborted))
                return Results.Problem(title: "Forbidden",
                    detail: refusal ?? DefaultRefusal(componentKey),
                    statusCode: StatusCodes.Status403Forbidden);

            return await next(context);
        };
}
