using System.Security.Claims;
using Enhance.Api.Common;
using Enhance.Api.Infrastructure.Sms;
using Enhance.Api.Infrastructure.Tenancy;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Auth;

public sealed record LoginRequest(string Email, string Password);

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

/// <summary>
/// The number a reset code would go to. Written by the person themselves, and empty is a real answer.
/// <c>Country</c> is the country the person picked, as a two letter code: it is what makes a number typed in local
/// form storable, and it is never inferred from the digits when it is absent.
/// </summary>
public sealed record ChangePhoneRequest(string? Phone, string? Country = null);

/// <summary>
/// The workspace the signed in person is inside. <c>Slug</c> is what the address and the links use, <c>Name</c> is
/// what a screen shows, <c>Id</c> is what a request or a report keys on. Nothing else: a session payload is not
/// the place for a plan, a quota or a domain, and every one of those is already answered by its own endpoint.
/// </summary>
public sealed record TenantRefDto(Guid Id, string Name, string Slug);

public sealed record UserDto(Guid Id, string Email, string FullName, string? JobTitle, bool IsActive, string[] Roles,
    DateTimeOffset CreatedAt, TenantRefDto? Tenant, string[] RoleLabels,
    /// <summary>
    /// The mobile number on the account, in international form, or null. The account screen shows it and the password
    /// reset sends its code here; a person with none still resets with the emailed link alone.
    /// </summary>
    string? PhoneNumber = null,
    /// <summary>
    /// The person's photo, as the address the media store serves it from, or null when they have none. The account
    /// screen shows it and every list that names a person can use it. It is the same value the avatar upload writes
    /// (storage.PublicUrl), so a client never has to know where the bytes live - and when the store moves, this
    /// field does not change.
    /// </summary>
    string? AvatarUrl = null);

public sealed record LoginResponse(string Token, DateTimeOffset ExpiresAt, UserDto User);

public static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/auth").WithTags("Auth");

        group.MapPost("/login", async (LoginRequest request, UserManager<AppUser> users, TokenService tokens,
            AppDbContext db, ITenantContext tenant, HttpContext http, ILookupNormalizer lookup, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
                return new FieldErrors().Email("email", request.Email).Required("password", request.Password).Problem();

            // The workspace used to have to arrive in the address or the X-Tenant header, and this route is now
            // tenant free: a person who signed up yesterday knows their email, not the address they were given, and
            // there is no welcome mail to remind them yet. So when nothing has resolved a workspace for this
            // request, the account's own record decides which one the sign-in is for, and the rest of the handler
            // runs exactly as if the address had named it. This is the only place in the application where a
            // workspace is chosen by anything other than the address, and it decides where to look for the person,
            // never what they may do once signed in: the token still carries that workspace and every later
            // request is bound to it.
            if (!tenant.IsResolved)
            {
                var normalized = lookup.NormalizeEmail(request.Email.Trim()) ?? request.Email.Trim().ToUpperInvariant();
                var account = await db.Users.IgnoreQueryFilters().AsNoTracking()
                    .Where(u => u.DeletedAt == null &&
                                (u.NormalizedEmail == normalized || u.NormalizedUserName == normalized))
                    .Select(u => new { u.TenantId })
                    .FirstOrDefaultAsync(ct);

                // An unknown email gets the same answer as a wrong password: the address of a workspace is not
                // something this route should reveal to someone who cannot already sign in to it.
                if (account is null) return ApiResults.Unauthorized();

                var workspace = await db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Id == account.TenantId, ct);
                // Removal is checked first so a person is told what actually happened to their workspace, not that it
                // is switched off: a removed workspace is both, and "deleted" is the true one.
                if (workspace?.DeletedAt is not null) return ApiResults.Forbidden("This workspace has been deleted.");
                // A code as well as the sentence: the console says this in the reader's language, and a generic
                // "not allowed" would tell a switched-off person to check their password or ask for permission.
                if (workspace is null || !workspace.IsActive)
                    return ApiResults.Forbidden("This workspace is switched off.", "auth.workspace_off");

                tenant.Set(workspace);
                http.Items["tenant"] = workspace.Slug;
                http.Response.Headers[TenantResolutionMiddleware.HeaderName] = workspace.Slug;
            }

            var user = await users.FindByEmailAsync(request.Email.Trim());
            if (user is null) return ApiResults.Unauthorized();
            if (!user.IsActive)
                    return ApiResults.Forbidden("This account is disabled.", "auth.account_disabled");
            if (!await users.CheckPasswordAsync(user, request.Password)) return ApiResults.Unauthorized();

            var roles = await users.GetRolesAsync(user);
            var (token, expiresAt) = tokens.Create(user, roles);

            // The body and the claim are built from the same value, user.TenantId, in the same request, so a
            // client can trust either one: the token says which workspace the request is bound to, and this
            // object says which workspace that is, in words.
            return Results.Ok(new LoginResponse(token, expiresAt,
                new UserDto(user.Id, user.Email ?? string.Empty, user.FullName, user.JobTitle, user.IsActive,
                    RuleSet.Ordered(roles).ToArray(), user.CreatedAt, await TenantRefAsync(db, user.TenantId, ct),
                    Domain.Validation.RoleLabels.Of(RuleSet.Ordered(roles)), PhoneNumbers.Normalize(user.PhoneNumber),
                    user.AvatarUrl)));
        })
        .WithName("Login")
        .AllowAnonymous()
        .RequireRateLimiting("login");

        group.MapGet("/me", async (ClaimsPrincipal principal, UserManager<AppUser> users, AppDbContext db, CancellationToken ct) =>
        {
            var id = principal.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!Guid.TryParse(id, out var userId)) return ApiResults.Unauthorized();
            var user = await users.FindByIdAsync(userId.ToString());
            if (user is null) return ApiResults.Unauthorized();
            var roles = await users.GetRolesAsync(user);
            return Results.Ok(new UserDto(user.Id, user.Email ?? string.Empty, user.FullName, user.JobTitle, user.IsActive,
                RuleSet.Ordered(roles).ToArray(), user.CreatedAt, await TenantRefAsync(db, user.TenantId, ct),
                Domain.Validation.RoleLabels.Of(RuleSet.Ordered(roles)), PhoneNumbers.Normalize(user.PhoneNumber),
                user.AvatarUrl));
        })
        .WithName("Me")
        .RequireAuthorization();

        // The token stops here: ASP.NET Identity's FindByIdAsync and ChangePasswordAsync take no CancellationToken, so there
        // is nothing to thread it into. It is accepted anyway, so every endpoint has the same signature and a new one
        // cannot be added without it.
        group.MapPost("/change-password", async (ChangePasswordRequest request, ClaimsPrincipal principal, UserManager<AppUser> users, CancellationToken _) =>
        {
            var id = principal.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!Guid.TryParse(id, out var userId)) return ApiResults.Unauthorized();
            var user = await users.FindByIdAsync(userId.ToString());
            if (user is null) return ApiResults.Unauthorized();

            if (string.IsNullOrWhiteSpace(request.NewPassword) || request.NewPassword.Length < 8)
                return new FieldErrors().Length("newPassword", request.NewPassword, RuleSet.PasswordMin, RuleSet.PasswordMax).Problem();

            var result = await users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
            if (!result.Succeeded)
                return ApiResults.BadRequest(string.Join(" ", result.Errors.Select(e => e.Description)));

            return Results.NoContent();
        })
        .WithName("ChangePassword")
        .RequireAuthorization();

        // The mobile number a reset code would go to. The person sets it themselves, because they are the one who knows
        // it, and it is never verified by a code here: the emailed link stays the primary way in, so a wrong number can
        // never lock anybody out. It is stored in international form because that is the only form a gateway can dial.
        // The token stops here for the same reason as change-password: this path goes through UserManager, which takes none.
        group.MapPatch("/phone", async (ChangePhoneRequest request, ClaimsPrincipal principal, UserManager<AppUser> users, CancellationToken _) =>
        {
            var id = principal.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!Guid.TryParse(id, out var userId)) return ApiResults.Unauthorized();
            var user = await users.FindByIdAsync(userId.ToString());
            if (user is null) return ApiResults.Unauthorized();

            if (string.IsNullOrWhiteSpace(request.Phone))
            {
                var cleared = await users.SetPhoneNumberAsync(user, null);
                if (!cleared.Succeeded)
                    return ApiResults.BadRequest(string.Join(" ", cleared.Errors.Select(e => e.Description)));
                return Results.Ok(new { phoneNumber = (string?)null });
            }

            // The client's number is read here, not trusted: what is stored is the international form, and a number
            // that is the wrong length for its own country is refused rather than saved. A number the gateway cannot
            // dial is worse than no number at all, because the account believes it can be reached.
            var parsed = PhoneNumbers.Parse(request.Phone, request.Country);
            if (!parsed.Ok)
            {
                var field = parsed.Problem == PhoneProblem.UnknownCountry ? "country" : "phone";
                return new FieldErrors()
                    .Custom(field, true, parsed.Message(field))
                    // The same refusal in a form a screen can write itself: the code names the rule, the parameters
                    // are the values behind it, and errors keeps the English sentence for logs and old clients.
                    .Code(field, parsed.Code, parsed.Params)
                    .Problem();
            }

            var saved = await users.SetPhoneNumberAsync(user, parsed.Number);
            if (!saved.Succeeded)
                return ApiResults.BadRequest(string.Join(" ", saved.Errors.Select(e => e.Description)));
            return Results.Ok(new { phoneNumber = parsed.Number });
        })
        .WithName("ChangePhone")
        .RequireAuthorization();

        return app;
    }

    /// <summary>
    /// The workspace as the session payload names it. Read from the person's own record, which is the value the
    /// token claim is signed from; the tenant binding middleware has already refused any request where those two
    /// could differ. Null only if the workspace row is gone, which is a broken account rather than a platform
    /// wide one: every account in this application belongs to exactly one workspace, including the operator's.
    /// </summary>
    private static async Task<TenantRefDto?> TenantRefAsync(AppDbContext db, Guid tenantId, CancellationToken ct) =>
        await db.Tenants.AsNoTracking()
            .Where(t => t.Id == tenantId)
            .Select(t => new TenantRefDto(t.Id, t.Name, t.Slug))
            .FirstOrDefaultAsync(ct);
}
