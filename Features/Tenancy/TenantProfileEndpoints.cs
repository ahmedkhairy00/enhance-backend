using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Infrastructure;
using Enhance.Api.Infrastructure.Media;
using Enhance.Api.Infrastructure.Storage;
using Enhance.Api.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Enhance.Api.Features.Tenancy;

/// <summary>
/// The company's own profile: the mark on its public page, and the few facts the desk reads back.
///
/// Two projections and two routes, never one route with a flag. The public one answers a visitor and carries the name,
/// the address segment and the logo, and nothing else: an anonymous caller must not be able to learn from it whether
/// the workspace is licensed, how many people are on it, or what it pays for. The admin one answers the workspace's own
/// admin and is the only one that carries the rest.
/// </summary>
public static class TenantProfileEndpoints
{
    /// <summary>What the public page is allowed to know. A test pins this list, so a field added here has to be argued for.</summary>
    public sealed record PublicTenantProfile(string Name, string Slug, string? LogoUrl, string? Phone, string? Email,
        string? Address);

    /// <summary>What an admin types to publish the company's own details. Empty clears a field.</summary>
    public sealed record TenantContactRequest(string? Phone, string? Email, string? Address);

    /// <summary>The same company as its own admin reads it.</summary>
    public sealed record TenantProfile(Guid Id, string Name, string Slug, string? LogoUrl, string? PrimaryDomain,
        string Plan, bool IsActive, DateTimeOffset CreatedAt, string? Phone, string? Email, string? Address);

    private static readonly HashSet<string> AllowedLogoTypes = new(StringComparer.OrdinalIgnoreCase)
    { "image/jpeg", "image/png", "image/webp", "image/gif", "image/bmp", "image/tiff" };

    public static IEndpointRouteBuilder MapTenantProfileEndpoints(this IEndpointRouteBuilder app)
    {
        // The public page's own read. It resolves the workspace from the address it was called on, the same way every
        // other public route does, and it needs no token.
        app.MapGet("/public/tenant", async (TenantContext tenant, AppDbContext db, CancellationToken ct) =>
        {
            var row = await db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tenant.TenantId, ct);
            if (row is null) return ApiResults.NotFound("That workspace does not exist.");

            return Results.Ok(new PublicTenantProfile(row.Name, row.Slug, row.LogoUrl, row.PublicPhone,
                row.PublicEmail, row.PublicAddress));
        })
        .WithTags("Public: tenant")
        .WithName("PublicTenantProfile");

        var admin = app.MapGroup("/tenant").WithTags("Tenant: profile").RequireAuthorization("Admin");

        admin.MapGet("/profile", async (TenantContext tenant, AppDbContext db, CancellationToken ct) =>
        {
            var row = await db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tenant.TenantId, ct);
            if (row is null) return ApiResults.NotFound("That workspace does not exist.");

            return Results.Ok(ToProfile(row));
        })
        .WithName("TenantProfile");

        // The company's published details are its own to set, and the public page reads them from the same row. An empty
        // field is cleared, not stored as an empty string, so the page can tell "not published" from "published blank".
        admin.MapPut("/profile", async (TenantContactRequest request, TenantContext tenant, AppDbContext db,
            CancellationToken ct) =>
        {
            var phone = Clean(request.Phone);
            var email = Clean(request.Email);
            var address = Clean(request.Address);

            if (phone is { Length: > 40 }) return ApiResults.BadRequest("phone must be at most 40 characters.");
            if (email is { Length: > 200 }) return ApiResults.BadRequest("email must be at most 200 characters.");
            if (address is { Length: > 300 }) return ApiResults.BadRequest("address must be at most 300 characters.");
            if (email is not null && !IsEmail(email)) return ApiResults.BadRequest("email must be an address.");

            var row = await db.Tenants.FirstOrDefaultAsync(t => t.Id == tenant.TenantId, ct);
            if (row is null) return ApiResults.NotFound("That workspace does not exist.");

            row.PublicPhone = phone;
            row.PublicEmail = email;
            row.PublicAddress = address;
            await db.SaveChangesAsync(ct);

            return Results.Ok(ToProfile(row));
        })
        .WithName("UpdateTenantProfile");

        // The logo goes through the same storage service and the same rules the listings' pictures do: checked by its
        // bytes rather than its name, capped at the media limit, and stored as WebP so one upload serves every size the
        // page asks for.
        admin.MapPost("/profile/logo", async (HttpContext http, TenantContext tenant, AppDbContext db,
            IStorageService storage, ImagePipeline images, IOptions<MediaOptions> options, CancellationToken ct) =>
        {
            if (!http.Request.HasFormContentType)
                return ApiResults.BadRequest("Send the logo as multipart/form-data in the field 'file'.");

            var form = await http.Request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file");
            if (file is null || file.Length == 0) return ApiResults.BadRequest("A logo is required.");
            if (file.Length > options.Value.MaxUploadBytes)
                return ApiResults.BadRequest(
                    $"The logo is larger than the {options.Value.MaxUploadBytes / (1024 * 1024)} MB limit.");

            var contentType = file.ContentType ?? string.Empty;
            if (!AllowedLogoTypes.Contains(contentType))
                return ApiResults.BadRequest($"Unsupported content type '{contentType}'. A logo is an image.");

            await using var stream = file.OpenReadStream();
            var typeError = await FileTypeValidator.ValidateAsync(stream, contentType, ct);
            if (typeError is not null) return ApiResults.BadRequest(typeError);
            stream.Position = 0;

            // The logo is stored as one WebP at the size it was sent: a mark is drawn at a fixed size on the page, so
            // the renditions a listing's photograph needs would be five copies of the same picture.
            await using var logoStream = await images.ToWebpAsync(stream, ct);

            var row = await db.Tenants.FirstOrDefaultAsync(t => t.Id == tenant.TenantId, ct);
            if (row is null) return ApiResults.NotFound("That workspace does not exist.");

            var key = $"tenant/{tenant.TenantId}/logo/{Guid.NewGuid():N}.webp";
            await storage.SaveAsync(logoStream, key, "image/webp", ct);
            row.LogoUrl = storage.PublicUrl(key);
            await db.SaveChangesAsync(ct);

            return Results.Ok(new { logoUrl = row.LogoUrl });
        })
        .WithName("UploadTenantLogo");

        // Clearing it puts the page back to the platform mark. The stored file stays where it is: nothing in this
        // application deletes bytes, and a stale file nobody references is cheaper than a page showing a broken image.
        admin.MapDelete("/profile/logo", async (TenantContext tenant, AppDbContext db, CancellationToken ct) =>
        {
            var row = await db.Tenants.FirstOrDefaultAsync(t => t.Id == tenant.TenantId, ct);
            if (row is null) return ApiResults.NotFound("That workspace does not exist.");

            row.LogoUrl = null;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { logoUrl = (string?)null });
        })
        .WithName("ClearTenantLogo");

        return app;
    }

    private static TenantProfile ToProfile(Tenant row) =>
        new(row.Id, row.Name, row.Slug, row.LogoUrl, row.PrimaryDomain, row.Plan, row.IsActive, row.CreatedAt,
            row.PublicPhone, row.PublicEmail, row.PublicAddress);

    private static string? Clean(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    private static bool IsEmail(string value) =>
        value.Contains('@', StringComparison.Ordinal) && value.IndexOf('@') > 0 &&
        value.LastIndexOf('@') < value.Length - 1 && !value.Contains(' ', StringComparison.Ordinal);
}
