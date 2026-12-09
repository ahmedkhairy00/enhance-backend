using System.Security.Claims;
using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Auth;

public sealed record LoginRequest(string Email, string Password);

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

/// <summary>
/// The workspace the signed in person is inside. <c>Slug</c> is what the address and the links use, <c>Name</c> is
/// what a screen shows, <c>Id</c> is what a request or a report keys on. Nothing else: a session payload is not
/// the place for a plan, a quota or a domain, and every one of those is already answered by its own endpoint.
/// </summary>
public sealed record TenantRefDto(Guid Id, string Name, string Slug);

public sealed record UserDto(Guid Id, string Email, string FullName, string? JobTitle, bool IsActive, string[] Roles,
    DateTimeOffset CreatedAt, TenantRefDto? Tenant);

public sealed record LoginResponse(string Token, DateTimeOffset ExpiresAt, UserDto User);

public static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/auth").WithTags("Auth");

        group.MapPost("/login", async (LoginRequest request, UserManager<AppUser> users, TokenService tokens,
            AppDbContext db, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
                return new FieldErrors().Email("email", request.Email).Required("password", request.Password).Problem();

            var user = await users.FindByEmailAsync(request.Email.Trim());
            if (user is null) return ApiResults.Unauthorized();
            if (!user.IsActive) return ApiResults.Forbidden("This account is disabled.");
            if (!await users.CheckPasswordAsync(user, request.Password)) return ApiResults.Unauthorized();

            var roles = await users.GetRolesAsync(user);
            var (token, expiresAt) = tokens.Create(user, roles);

            // The body and the claim are built from the same value, user.TenantId, in the same request, so a
            // client can trust either one: the token says which workspace the request is bound to, and this
            // object says which workspace that is, in words.
            return Results.Ok(new LoginResponse(token, expiresAt,
                new UserDto(user.Id, user.Email ?? string.Empty, user.FullName, user.JobTitle, user.IsActive,
                    RuleSet.Ordered(roles).ToArray(), user.CreatedAt, await TenantRefAsync(db, user.TenantId, ct))));
        })
        .WithName("Login")
        .AllowAnonymous();

        group.MapGet("/me", async (ClaimsPrincipal principal, UserManager<AppUser> users, AppDbContext db, CancellationToken ct) =>
        {
            var id = principal.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!Guid.TryParse(id, out var userId)) return ApiResults.Unauthorized();
            var user = await users.FindByIdAsync(userId.ToString());
            if (user is null) return ApiResults.Unauthorized();
            var roles = await users.GetRolesAsync(user);
            return Results.Ok(new UserDto(user.Id, user.Email ?? string.Empty, user.FullName, user.JobTitle, user.IsActive,
                RuleSet.Ordered(roles).ToArray(), user.CreatedAt, await TenantRefAsync(db, user.TenantId, ct)));
        })
        .WithName("Me")
        .RequireAuthorization();

        group.MapPost("/change-password", async (ChangePasswordRequest request, ClaimsPrincipal principal, UserManager<AppUser> users) =>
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
