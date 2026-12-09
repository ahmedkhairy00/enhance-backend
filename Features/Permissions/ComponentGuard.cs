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
public static class ComponentGuard
{
    public static Func<EndpointFilterInvocationContext, EndpointFilterDelegate, ValueTask<object?>> Require(string componentKey) =>
        async (context, next) =>
        {
            var http = context.HttpContext;
            var db = http.RequestServices.GetRequiredService<AppDbContext>();
            var principal = http.User;
            var userId = Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : (Guid?)null;
            var roles = principal.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList();

            if (!await ComponentResolver.HoldsAsync(db, userId, roles, componentKey, http.RequestAborted))
                return Results.Problem(title: "Forbidden",
                    detail: $"This screen is switched off for your account ('{componentKey}'). A workspace admin can switch it back on.",
                    statusCode: StatusCodes.Status403Forbidden);

            return await next(context);
        };
}
