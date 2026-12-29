using System.Security.Cryptography;
using System.Text;
using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Enhance.Api.Features.Tenancy;
using Enhance.Api.Infrastructure.Configuration;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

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
/// The operator is an account <em>inside the platform's own workspace</em>, the one <c>Tenancy:DefaultSlug</c> names,
/// holding that workspace's Admin role and the PlatformOwner role. It is not an identity that belongs to no workspace,
/// and the route does not create a workspace for it. Both of those were tried and both are wrong for the same reason:
/// the console edits the platform's own front page, and that page is a row in the platform workspace's content
/// (see <see cref="PlatformPageEnsure"/>). An operator bound to a workspace of his own would open the front page
/// screen on an empty page in that workspace and save into it while the real page on the public site stayed untouched;
/// an operator bound to no workspace at all would read the content tables with no tenant, which widens them to every
/// workspace instead of failing. Being in the platform's own workspace is what makes the console point at the right
/// page. It is also the shape the seeder has always used: it creates its admin in the default workspace and grants
/// PlatformOwner to it.
///
/// The key it demands is configuration, never code: with no <c>Setup:FirstOwnerKey</c> set, the route is not mapped at
/// all. A deployment that has not asked for a bootstrap has nothing to find.
/// </summary>
public static class FirstOwnerEndpoints
{
    public const string KeySetting = "Setup:FirstOwnerKey";

    /// <summary>The setting that names the platform's own workspace, which is the one the operator is created in.</summary>
    public const string WorkspaceSetting = "Tenancy:DefaultSlug";

    /// <summary>The role the platform console asks for. One constant, so the grant and the check cannot drift.</summary>
    private const string OperatorRole = "PlatformOwner";

    public static IEndpointRouteBuilder MapFirstOwnerEndpoints(this IEndpointRouteBuilder app)
    {
        var configured = Settings.Read(app.ServiceProvider.GetRequiredService<IConfiguration>(), KeySetting);
        // No key, no route. An endpoint that exists and refuses would still be an endpoint an attacker can find.
        if (string.IsNullOrWhiteSpace(configured)) return app;

        app.MapPost("/setup/first-owner", async (FirstOwnerRequest request, UserManager<AppUser> users,
            RoleManager<IdentityRole<Guid>> roles, AppDbContext db, IConfiguration config,
            ILoggerFactory loggers, HttpContext http, CancellationToken ct) =>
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

            // The workspace the platform itself lives in. This route never creates one: a workspace made only to hold
            // the operator would appear in the console's own list and counts as a company, would serve an empty public
            // site at its slug, and would not be the workspace whose front page the console edits.
            var slug = Settings.Read(config, WorkspaceSetting);
            if (string.IsNullOrWhiteSpace(slug))
            {
                logger.LogWarning(
                    "First-owner setup refused: {Setting} is not set, so there is no workspace to create the platform owner in. From {Address}.",
                    WorkspaceSetting, address);
                return Results.Problem(
                    $"{WorkspaceSetting} is not set, so there is no workspace to create the platform owner in.",
                    statusCode: StatusCodes.Status400BadRequest);
            }

            var workspace = await db.Tenants.AsNoTracking()
                .FirstOrDefaultAsync(t => t.Slug == slug && t.IsActive, ct);
            if (workspace is null)
            {
                var active = await db.Tenants.AsNoTracking().Where(t => t.IsActive)
                    .Select(t => t.Slug).OrderBy(s => s).ToListAsync(ct);
                logger.LogWarning(
                    "First-owner setup refused: no active workspace has the slug {Slug} that {Setting} names. The active slugs are {Slugs}. From {Address}.",
                    slug, WorkspaceSetting, active.Count == 0 ? "(none)" : string.Join(", ", active), address);
                return Results.Problem(
                    $"No active workspace has the slug '{slug}' that {WorkspaceSetting} names. The platform owner is created inside the platform's own workspace, so that workspace has to exist first.",
                    statusCode: StatusCodes.Status400BadRequest);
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

            // Everything below writes. One transaction, because a half-made owner is worse than none at all: the
            // platform would count an owner it cannot sign in as, and this route would refuse every later attempt
            // because that owner exists. Nothing here is committed unless every step succeeded.
            await using var transaction = await db.Database.BeginTransactionAsync(ct);

            // The two role rows come first, before any account exists, and their results are read rather than thrown
            // away. A database that has never been seeded has neither role, and this route was first reported failing
            // exactly there: the role creation was awaited, its result dropped, the grant that followed failed with a
            // sentence about the role, and an account was left behind holding nothing.
            foreach (var role in new[] { OperatorRole, WorkspaceOwner.Role })
            {
                if (await roles.RoleExistsAsync(role)) continue;

                var made = await roles.CreateAsync(new IdentityRole<Guid>(role) { Id = Guid.NewGuid() });
                if (made.Succeeded) continue;

                var why = string.Join("; ", made.Errors.Select(e => e.Description));
                logger.LogError("First-owner setup could not create the {Role} role: {Why}. From {Address}.",
                    role, why, address);
                return Results.Problem($"The {role} role does not exist and could not be created: {why}",
                    statusCode: StatusCodes.Status500InternalServerError);
            }

            // The account is created the way the seeder creates its admin: an ordinary workspace user with the same
            // hashing and the same identity rules, inside the platform's own workspace, and then given its roles.
            // Nothing here is a second implementation of either.
            var account = new AppUser
            {
                UserName = email,
                Email = email,
                FullName = fullName,
                TenantId = workspace.Id,
                EmailConfirmed = true,
                IsActive = true
            };

            var created = await users.CreateAsync(account, request.Password!);
            if (!created.Succeeded)
            {
                var why = string.Join(" ", created.Errors.Select(e => e.Description));
                logger.LogWarning("First-owner setup could not create {Email} in {Slug}: {Why}. From {Address}.",
                    email, slug, why, address);
                return Results.Problem(why, statusCode: StatusCodes.Status400BadRequest);
            }

            // PlatformOwner first, because it is the grant that ends the bootstrap and the one worth naming first if
            // anything goes wrong. The workspace role follows: it is what a person who runs the platform's own site
            // would hold anyway, and the console does not depend on it.
            foreach (var role in new[] { OperatorRole, WorkspaceOwner.Role })
            {
                var granted = await users.AddToRoleAsync(account, role);
                if (granted.Succeeded) continue;

                var why = string.Join("; ", granted.Errors.Select(e => e.Description));
                logger.LogError("First-owner setup could not grant {Role} to {Email} in {Slug}: {Why}. From {Address}.",
                    role, email, slug, why, address);
                return Results.Problem($"The account could not be given the {role} role: {why}",
                    statusCode: StatusCodes.Status500InternalServerError);
            }

            await transaction.CommitAsync(ct);

            // Who used it, when, and from where. The project has no audit table for privileged actions, so this is a
            // structured log line rather than a row: it names the account, the workspace, the roles and the address.
            logger.LogWarning(
                "First platform owner created: {Email}, roles {OperatorRole} and {WorkspaceRole}, in the platform workspace {Slug}, from {Address}.",
                email, OperatorRole, WorkspaceOwner.Role, slug, address);

            return Results.Created("/api/setup/first-owner",
                new { email, role = OperatorRole, workspace = slug });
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
