using System.Security.Claims;
using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Features.Auth;
using Enhance.Api.Infrastructure.Email;
using Enhance.Api.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Owner;

public sealed record OwnerSignupRequest(string? FullName, string? Email, string? Phone, string? Password);
public sealed record OwnerSigninRequest(string? Email, string? Password);
public sealed record OwnerPasswordRequest(string? Email, string? Language);
public sealed record OwnerPasswordResetRequest(string? Token, string? NewPassword);

/// <summary>The owner's own record as the API says it. The password hash is not a field here and never will be.</summary>
public sealed record OwnerProfileDto(Guid Id, string FullName, string Email, string Phone, string Status,
    bool IsActive, DateTimeOffset CreatedAt);

/// <summary>
/// The owner's door: register, sign in, read yourself, and get back in without an administrator.
///
/// An owner is not a workspace user. He works with several companies and belongs to none of them, so his token carries
/// the owner claim and no workspace, and every owner route reads his id from that claim alone. The company side refuses
/// his token at the workspace door, and the owner tables filter on the owner context, which only a signed claim fills.
/// </summary>
public static class OwnerAuthEndpoints
{
    /// <summary>Thirty minutes, the same window the workspace reset gives.</summary>
    public const int TokenMinutes = 30;

    private const int MinPasswordLength = 8;

    public static IEndpointRouteBuilder MapOwnerAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/owner/auth").WithTags("Owner: account");

        group.MapPost("/signup", async (OwnerSignupRequest request, AppDbContext db,
            IPasswordHasher<OwnerAccount> hasher, TokenService tokens, CancellationToken ct) =>
        {
            var fullName = (request.FullName ?? string.Empty).Trim();
            var email = (request.Email ?? string.Empty).Trim().ToLowerInvariant();
            var phone = (request.Phone ?? string.Empty).Trim();

            if (fullName.Length == 0) return ApiResults.BadRequest("fullName is required.");
            if (fullName.Length > 160) return ApiResults.BadRequest("fullName must be at most 160 characters.");
            if (!IsEmail(email)) return ApiResults.BadRequest("email must be an address.");
            if (phone.Length < 8) return ApiResults.BadRequest("phone is required.");
            if (phone.Length > 24) return ApiResults.BadRequest("phone must be at most 24 characters.");
            if (Problem(request.Password) is { } passwordProblem) return ApiResults.BadRequest(passwordProblem);

            // The query filter already hides deleted owners, and the unique index behind it is filtered the same way, so
            // an address freed by a deleted account is free here too.
            // Across the whole table: the owner filter only shows an owner his own row, so a lookup that went through
            // it would answer "no account with that address" to every stranger, including one signing in.
            if (await db.OwnerAccounts.IgnoreQueryFilters().AnyAsync(o => o.DeletedAt == null && o.Email == email, ct))
                return ApiResults.Coded(StatusCodes.Status409Conflict, "Conflict",
                    "An owner account already uses that address.", "owner.email_taken");

            var owner = new OwnerAccount
            {
                FullName = fullName,
                Email = email,
                Phone = phone,
                Status = OwnerVerificationStatus.Unverified
            };
            owner.PasswordHash = hasher.HashPassword(owner, request.Password!);
            owner.PasswordChangedAt = DateTimeOffset.UtcNow;

            db.OwnerAccounts.Add(owner);
            await db.SaveChangesAsync(ct);

            var (token, expiresAt) = tokens.CreateOwner(owner);
            return Results.Created("/api/owner/auth/me", new { token, expiresAt, owner = Profile(owner) });
        })
        .WithName("OwnerSignup");

        group.MapPost("/signin", async (OwnerSigninRequest request, AppDbContext db,
            IPasswordHasher<OwnerAccount> hasher, TokenService tokens, CancellationToken ct) =>
        {
            var email = (request.Email ?? string.Empty).Trim().ToLowerInvariant();
            var password = request.Password ?? string.Empty;

            var owner = await db.OwnerAccounts.IgnoreQueryFilters()
                .FirstOrDefaultAsync(o => o.DeletedAt == null && o.Email == email, ct);
            // One answer for an unknown address and a wrong password: which of the two it was is not the caller's to learn.
            if (owner is null || owner.PasswordHash is null)
                return ApiResults.Coded(StatusCodes.Status401Unauthorized, "Unauthorized",
                    "Those details do not match an owner account.", "owner.sign_in_refused");
            if (hasher.VerifyHashedPassword(owner, owner.PasswordHash, password) == PasswordVerificationResult.Failed)
                return ApiResults.Coded(StatusCodes.Status401Unauthorized, "Unauthorized",
                    "Those details do not match an owner account.", "owner.sign_in_refused");
            if (!owner.IsActive) return ApiResults.Coded(StatusCodes.Status403Forbidden, "Forbidden",
                    "This owner account is switched off.", "owner.account_switched_off");

            var (token, expiresAt) = tokens.CreateOwner(owner);
            return Results.Ok(new { token, expiresAt, owner = Profile(owner) });
        })
        .WithName("OwnerSignin");

        group.MapGet("/me", async (ClaimsPrincipal principal, AppDbContext db, CancellationToken ct) =>
        {
            if (OwnerId(principal) is not { } id) return ApiResults.Unauthorized();
            var owner = await db.OwnerAccounts.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(o => o.DeletedAt == null && o.Id == id, ct);
            return owner is null ? ApiResults.NotFound("Owner account not found.") : Results.Ok(Profile(owner));
        })
        .WithName("OwnerMe")
        .RequireAuthorization("owner");

        // The same answer whether or not the address is known: an owner's address is not a thing a stranger may test for.
        group.MapPost("/password/request", async (OwnerPasswordRequest request, AppDbContext db, IEmailSender email,
            ILoggerFactory logs, CancellationToken ct) =>
        {
            var log = logs.CreateLogger("OwnerPasswordReset");
            var address = (request.Email ?? string.Empty).Trim().ToLowerInvariant();
            var owner = IsEmail(address)
                ? await db.OwnerAccounts.IgnoreQueryFilters()
                    .FirstOrDefaultAsync(o => o.DeletedAt == null && o.Email == address, ct)
                : null;

            if (owner is not null && owner.IsActive)
            {
                var now = DateTimeOffset.UtcNow;
                var raw = OneTimeSecret.NewToken();
                db.OwnerPasswordResetTokens.Add(new OwnerPasswordResetToken
                {
                    OwnerAccountId = owner.Id,
                    TokenHash = OneTimeSecret.Hash(raw),
                    CreatedAt = now,
                    ExpiresAt = now.AddMinutes(TokenMinutes),
                    Language = request.Language
                });
                await db.SaveChangesAsync(ct);

                try
                {
                    await email.SendAsync(new EmailMessage(
                        owner.Email,
                        owner.FullName,
                        "Set a new password",
                        $"<p>Use this link within {TokenMinutes} minutes to set a new password for your owner account.</p>"
                        + $"<p><a href=\"/owner/reset/{raw}\">Set a new password</a></p>",
                        $"Use this link within {TokenMinutes} minutes to set a new password: /owner/reset/{raw}"), ct);
                }
                catch (Exception ex)
                {
                    // A mail server that is down must not tell a stranger whether the address exists, so the answer is
                    // the same and the failure is the log's business.
                    log.LogError(ex, "Owner password mail could not be sent");
                }
            }

            return Results.Ok(new { sent = true });
        })
        .WithName("OwnerPasswordRequest");

        group.MapPost("/password/reset", async (OwnerPasswordResetRequest request, AppDbContext db,
            IPasswordHasher<OwnerAccount> hasher, CancellationToken ct) =>
        {
            if (Problem(request.NewPassword) is { } passwordProblem) return ApiResults.BadRequest(passwordProblem);

            var raw = (request.Token ?? string.Empty).Trim();
            if (raw.Length == 0) return ApiResults.BadRequest("token is required.");
            var hash = OneTimeSecret.Hash(raw);
            var now = DateTimeOffset.UtcNow;

            var row = await db.OwnerPasswordResetTokens
                .FirstOrDefaultAsync(t => t.TokenHash == hash && t.UsedAt == null && t.SupersededAt == null && t.ExpiresAt > now, ct);
            if (row is null) return ApiResults.BadRequest("That link is not valid, or it has expired. Ask for a new one.");

            var owner = await db.OwnerAccounts.IgnoreQueryFilters()
                .FirstOrDefaultAsync(o => o.DeletedAt == null && o.Id == row.OwnerAccountId, ct);
            if (owner is null) return ApiResults.BadRequest("That link is not valid, or it has expired. Ask for a new one.");
            if (!owner.IsActive) return ApiResults.Coded(StatusCodes.Status403Forbidden, "Forbidden",
                    "This owner account is switched off.", "owner.account_switched_off");

            // The password changes first, and only then is the token spent: a request that fails to save must leave the
            // link usable rather than burn it.
            owner.PasswordHash = hasher.HashPassword(owner, request.NewPassword!);
            owner.PasswordChangedAt = now;
            row.UsedAt = now;

            var others = await db.OwnerPasswordResetTokens
                .Where(t => t.OwnerAccountId == owner.Id && t.Id != row.Id && t.UsedAt == null && t.SupersededAt == null)
                .ToListAsync(ct);
            foreach (var other in others) other.SupersededAt = now;

            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        })
        .WithName("OwnerPasswordReset");

        return app;
    }

    /// <summary>The owner the signed token names, or null when the request carries no owner claim.</summary>
    private static Guid? OwnerId(ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirstValue(OwnerClaims.OwnerClaim), out var id) ? id : null;

    /// <summary>What an owner may read about himself. Deliberately not the entity: the hash has no path into a response.</summary>
    private static OwnerProfileDto Profile(OwnerAccount owner) => new(
        owner.Id, owner.FullName, owner.Email, owner.Phone, owner.Status.ToString(), owner.IsActive, owner.CreatedAt);

    private static bool IsEmail(string value)
    {
        if (value.Length < 5 || value.Contains(' ')) return false;
        var at = value.IndexOf('@');
        return at > 0 && at < value.Length - 1 && value.IndexOf('.', at) > at;
    }

    /// <summary>The workspace rule, so an owner's password is not weaker than a company user's: eight characters, one digit.</summary>
    private static string? Problem(string? password)
    {
        if (string.IsNullOrEmpty(password)) return "password is required.";
        if (password.Length < MinPasswordLength) return $"password must be at least {MinPasswordLength} characters.";
        return password.Any(char.IsDigit) ? null : "password must contain at least one digit.";
    }
}
