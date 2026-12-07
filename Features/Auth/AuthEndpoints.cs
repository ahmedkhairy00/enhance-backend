using System.Security.Claims;
using Enhance.Api.Common;
using Enhance.Api.Domain;
using Microsoft.AspNetCore.Identity;

using Enhance.Api.Domain.Validation;

namespace Enhance.Api.Features.Auth;

public sealed record LoginRequest(string Email, string Password);

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

public sealed record UserDto(Guid Id, string Email, string FullName, string? JobTitle, bool IsActive, string[] Roles, DateTimeOffset CreatedAt);

public sealed record LoginResponse(string Token, DateTimeOffset ExpiresAt, UserDto User);

public static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/auth").WithTags("Auth");

        group.MapPost("/login", async (LoginRequest request, UserManager<AppUser> users, TokenService tokens) =>
        {
            if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
                return new FieldErrors().Email("email", request.Email).Required("password", request.Password).Problem();

            var user = await users.FindByEmailAsync(request.Email.Trim());
            if (user is null) return ApiResults.Unauthorized();
            if (!user.IsActive) return ApiResults.Forbidden("This account is disabled.");
            if (!await users.CheckPasswordAsync(user, request.Password)) return ApiResults.Unauthorized();

            var roles = await users.GetRolesAsync(user);
            var (token, expiresAt) = tokens.Create(user, roles);
            return Results.Ok(new LoginResponse(token, expiresAt,
                new UserDto(user.Id, user.Email ?? string.Empty, user.FullName, user.JobTitle, user.IsActive, roles.ToArray(), user.CreatedAt)));
        })
        .WithName("Login")
        .AllowAnonymous();

        group.MapGet("/me", async (ClaimsPrincipal principal, UserManager<AppUser> users) =>
        {
            var id = principal.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!Guid.TryParse(id, out var userId)) return ApiResults.Unauthorized();
            var user = await users.FindByIdAsync(userId.ToString());
            if (user is null) return ApiResults.Unauthorized();
            var roles = await users.GetRolesAsync(user);
            return Results.Ok(new UserDto(user.Id, user.Email ?? string.Empty, user.FullName, user.JobTitle, user.IsActive, roles.ToArray(), user.CreatedAt));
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
}
