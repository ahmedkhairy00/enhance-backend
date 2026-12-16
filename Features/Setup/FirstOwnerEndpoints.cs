using System.Security.Cryptography;
using System.Text;
using Enhance.Api.Common;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Enhance.Api.Features.Tenancy;
using Enhance.Api.Infrastructure.Configuration;
using Microsoft.AspNetCore.Identity;

namespace Enhance.Api.Features.Setup;

/// <summary>
/// What the bootstrap route takes. <paramref name="FullName"/> is optional: a caller that knows the operator's name
/// gives it, and one that does not leaves it empty rather than the route inventing a person from an email address.
/// </summary>
public sealed record FirstOwnerRequest(string Email, string Password, string Key, string? FullName = null);

/// <summary>
/// The one way to create the first platform owner on a deployment that has none.
///
/// A platform with no owner cannot be administered: every platform screen is behind the PlatformOwner role, and the
/// seeder only grants it to an account that already exists. That left the operator with no way in at all. This route
/// exists to solve exactly that once, and it stops being able to do anything the moment an owner exists - it refuses
/// before it reads the email, so it cannot be used later to mint privilege for a second account.
///
/// The key it demands is configuration, never code: with no <c>Setup:FirstOwnerKey</c> set, the route is not mapped at
/// all. A deployment that has not asked for a bootstrap has nothing to find.
/// </summary>
public static class FirstOwnerEndpoints
{
    public const string KeySetting = "Setup:FirstOwnerKey";

    /// <summary>The role the platform console asks for. One constant, so the grant and the check cannot drift.</summary>
    private const string OperatorRole = "PlatformOwner";

    public static IEndpointRouteBuilder MapFirstOwnerEndpoints(this IEndpointRouteBuilder app)
    {
        var configured = Settings.Read(app.ServiceProvider.GetRequiredService<IConfiguration>(), KeySetting);
        // No key, no route. An endpoint that exists and refuses would still be an endpoint an attacker can find.
        if (string.IsNullOrWhiteSpace(configured)) return app;

        app.MapPost("/setup/first-owner", async (FirstOwnerRequest request, UserManager<AppUser> users,
            RoleManager<IdentityRole<Guid>> roles, WorkspaceFactory workspaces, ILoggerFactory loggers, HttpContext http,
            CancellationToken ct) =>
        {
            var logger = loggers.CreateLogger("Enhance.Api.Setup.FirstOwner");
            var address = http.Connection.RemoteIpAddress?.ToString() ?? "unknown";

            // The owner check is first, before the email or the password is read: once a platform has an owner this
            // route is closed whatever the key says, and it must not be able to tell an attacker which accounts exist.
            var owners = await users.GetUsersInRoleAsync(OperatorRole);
            if (owners.Count > 0)
            {
                logger.LogWarning("First-owner setup refused: a platform owner already exists. From {Address}.", address);
                return Closed();
            }

            if (!KeyMatches(request.Key, configured!))
            {
                logger.LogWarning("First-owner setup refused: wrong key. From {Address}.", address);
                return Closed();
            }

            var errors = new FieldErrors()
                .Email("email", request.Email)
                .Custom("password", (request.Password?.Length ?? 0) < RuleSet.PasswordMin,
                    $"password must be at least {RuleSet.PasswordMin} characters.");
            if (errors.Any) return errors.Problem();

            var email = request.Email!.Trim().ToLowerInvariant();
            // The name the console shows under the account. A supplied one wins; the local part of the address is only
            // a fallback, because "name+owner" is not a person's name and the console prints it as one.
            var fullName = string.IsNullOrWhiteSpace(request.FullName)
                ? email.Split('@')[0]
                : request.FullName!.Trim();

            // The account is created the way signup and the workspace list create one - the workspace factory, the
            // same hashing, the same slug rules - and the role is granted through UserManager, which is the path the
            // seeder uses. Nothing here is a second implementation of either.
            //
            // The workspace is named "Platform owner" on purpose: every user row carries a workspace, so the operator
            // needs one, and a name that reads like a brokerage ("Enhance", or anything a customer might have) would
            // put a company in the platform list that is not one. The slug follows the name: platform-owner.
            //
            // The workspace is active, so its public page answers at /s/platform-owner like any other. This model has
            // no "created but unpublished" state - a workspace is either active or switched off, and switching this
            // one off would stop its owner signing in - so the page exists and is empty. Hiding it needs a new field
            // on Tenant, which is a bigger change than this route should carry.
            var created = await workspaces.CreateAsync(
                new[] { new WorkspaceRow("Platform owner", fullName, email, request.Password, null) }, null, false, ct);

            if (created.Created != 1 || created.Results.Count == 0 || created.Results[0].OwnerEmail is null)
            {
                var reason = created.Results.FirstOrDefault()?.Reason ?? "the workspace could not be created";
                logger.LogWarning("First-owner setup failed for {Email}: {Reason}. From {Address}.", email, reason, address);
                return Results.Problem(reason, statusCode: StatusCodes.Status400BadRequest);
            }

            var owner = await users.FindByEmailAsync(email);
            if (owner is null)
            {
                logger.LogWarning("First-owner setup created a workspace but no account for {Email}. From {Address}.", email, address);
                return Results.Problem("The account could not be created.", statusCode: StatusCodes.Status400BadRequest);
            }

            if (!await roles.RoleExistsAsync(OperatorRole))
                await roles.CreateAsync(new IdentityRole<Guid>(OperatorRole) { Id = Guid.NewGuid() });

            var granted = await users.AddToRoleAsync(owner, OperatorRole);
            if (!granted.Succeeded)
            {
                var why = string.Join("; ", granted.Errors.Select(e => e.Description));
                logger.LogError("First-owner setup could not grant {Role} to {Email}: {Why}. From {Address}.",
                    OperatorRole, email, why, address);
                return Results.Problem("The account was created but the platform role was not granted.",
                    statusCode: StatusCodes.Status500InternalServerError);
            }

            // Who used it, when, and from where. The project has no audit table for privileged actions, so this is a
            // structured log line rather than a row: it names the account, the role and the caller's address.
            logger.LogWarning("First platform owner created: {Email}, role {Role}, from {Address}.",
                email, OperatorRole, address);

            return Results.Created("/api/setup/first-owner", new { email, role = OperatorRole });
        }).WithTags("Setup").AllowAnonymous();

        return app;
    }

    /// <summary>
    /// The same answer for a wrong key and for a platform that already has an owner. Two different refusals would let
    /// somebody standing outside learn whether this deployment has been set up yet, which is the first thing worth
    /// knowing before trying anything else.
    /// </summary>
    private static IResult Closed() => Results.Problem("This setup route is closed.", statusCode: StatusCodes.Status403Forbidden);

    /// <summary>Fixed-time comparison, so the response time says nothing about how much of the key was right.</summary>
    private static bool KeyMatches(string? given, string configured)
    {
        if (string.IsNullOrEmpty(given)) return false;
        var a = Encoding.UTF8.GetBytes(given);
        var b = Encoding.UTF8.GetBytes(configured);
        return CryptographicOperations.FixedTimeEquals(a, b);
    }
}
