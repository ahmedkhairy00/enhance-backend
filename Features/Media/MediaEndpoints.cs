using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Infrastructure;
using Enhance.Api.Infrastructure.Media;
using Enhance.Api.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Enhance.Api.Features.Permissions;

namespace Enhance.Api.Features.Media;

public static class MediaEndpoints
{
    private static readonly HashSet<string> AllowedImageTypes = new(StringComparer.OrdinalIgnoreCase)
    { "image/jpeg", "image/png", "image/webp", "image/gif", "image/bmp", "image/tiff" };

    private static readonly HashSet<string> AllowedVideoTypes = new(StringComparer.OrdinalIgnoreCase)
    { "video/mp4", "video/quicktime", "video/webm" };

    public static IEndpointRouteBuilder MapMediaEndpoints(this IEndpointRouteBuilder app)
    {
        // The library is part of the site's content: the same people who may change the page may change its pictures.
        var admin = app.MapGroup("/admin/media").WithTags("Admin: Media").RequireAuthorization("Manager")
            .RequireComponent("admin.media");

        admin.MapPost("/", async (HttpContext http, AppDbContext db, MediaService mediaService,
            IStorageService storage, IOptions<MediaOptions> options,
            Enhance.Api.Infrastructure.Subscriptions.EntitlementService entitlements, CancellationToken ct) =>
        {
            if (!http.Request.HasFormContentType)
                return ApiResults.BadRequest("Send the file as multipart/form-data with the field name 'file'.");

            var form = await http.Request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file");
            if (file is null || file.Length == 0) return ApiResults.BadRequest("A file is required in the 'file' field.");
            if (file.Length > options.Value.MaxUploadBytes)
                return ApiResults.BadRequest($"File is larger than the {options.Value.MaxUploadBytes / (1024 * 1024)} MB limit.");

            var storageLimit = await entitlements.DenyReasonAsync(
                Enhance.Api.Infrastructure.Subscriptions.PlanLimit.StorageMb,
                (int)Math.Ceiling(file.Length / 1048576.0), ct);
            if (storageLimit is not null) return ApiResults.Forbidden(storageLimit);

            var contentType = file.ContentType ?? string.Empty;
            if (!AllowedImageTypes.Contains(contentType) && !AllowedVideoTypes.Contains(contentType))
                return ApiResults.BadRequest($"Unsupported content type '{contentType}'.");
            if (mediaService.VideoPassthrough && contentType.Equals("video/quicktime", StringComparison.OrdinalIgnoreCase))
                return ApiResults.BadRequest("Send MP4 or WebM video. Videos are stored as uploaded, and .mov does not play in Chrome or Firefox.");

            Guid? propertyId = Guid.TryParse(form["propertyId"], out var pid) ? pid : null;
            Guid? projectId = Guid.TryParse(form["projectId"], out var prid) ? prid : null;
            if (propertyId is null && projectId is null) return ApiResults.BadRequest("propertyId or projectId is required.");
            if (propertyId is not null && !await db.Properties.AnyAsync(p => p.Id == propertyId, ct))
                return ApiResults.NotFound("Property not found.");
            if (projectId is not null && !await db.Projects.AnyAsync(p => p.Id == projectId, ct))
                return ApiResults.NotFound("Project not found.");

            var isCover = bool.TryParse(form["isCover"], out var cover) && cover;
            var sortOrder = int.TryParse(form["sortOrder"], out var order) ? order : 0;

            var quotaError = await mediaService.QuotaErrorAsync(file.Length, ct);
            if (quotaError is not null) return ApiResults.Conflict(quotaError);

            await using var stream = file.OpenReadStream();
            if (stream.CanSeek)
            {
                var typeError = await FileTypeValidator.ValidateAsync(stream, contentType, ct);
                if (typeError is not null) return ApiResults.BadRequest(typeError);
                stream.Position = 0;
            }
            else
            {
                return ApiResults.BadRequest("The upload stream could not be validated.");
            }

            MediaAsset asset;
            try
            {
                asset = await mediaService.UploadAsync(stream, file.FileName, contentType, propertyId, projectId, isCover, ct);
            }
            catch (InvalidMediaStorageKeyException ex)
            {
                return new FieldErrors().Custom("file", true, ex.Message).Problem();
            }
            asset.SortOrder = sortOrder;
            await db.SaveChangesAsync(ct);

            return Results.Ok(MediaMapper.ToDto(asset, storage));
        })
        .WithName("UploadMedia");

        admin.MapDelete("/{id:guid}", async (Guid id, AppDbContext db, IMediaStore media, CancellationToken ct) =>
        {
            var asset = await db.MediaAssets.Include(m => m.Variants).FirstOrDefaultAsync(m => m.Id == id, ct);
            if (asset is null) return ApiResults.NotFound("Media not found.");

            await media.DeleteAsync(asset.StorageFileId, asset.StorageKey, ct);
            foreach (var variant in asset.Variants) await media.DeleteAsync(variant.StorageFileId, variant.StorageKey, ct);
            if (!string.IsNullOrWhiteSpace(asset.PosterKey)) await media.DeleteAsync(asset.PosterFileId, asset.PosterKey, ct);

            db.MediaAssets.Remove(asset);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        admin.MapPost("/{id:guid}/cover", async (Guid id, AppDbContext db, CancellationToken ct) =>
        {
            var asset = await db.MediaAssets.FirstOrDefaultAsync(m => m.Id == id, ct);
            if (asset is null) return ApiResults.NotFound("Media not found.");

            var siblings = await db.MediaAssets
                .Where(m => m.Id != id && ((asset.PropertyId != null && m.PropertyId == asset.PropertyId) ||
                                           (asset.ProjectId != null && m.ProjectId == asset.ProjectId)))
                .ToListAsync(ct);
            foreach (var sibling in siblings) sibling.IsCover = false;
            asset.IsCover = true;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        admin.MapGet("/", async (AppDbContext db, IStorageService storage, CancellationToken ct,
            Guid? propertyId = null, Guid? projectId = null, int page = 1, int pageSize = 40) =>
        {
            var query = db.MediaAssets.AsNoTracking().Include(m => m.Variants).AsQueryable();
            if (propertyId.HasValue) query = query.Where(m => m.PropertyId == propertyId);
            if (projectId.HasValue) query = query.Where(m => m.ProjectId == projectId);

            var (currentPage, size, skip) = Paging.Normalize(page, pageSize);
            var total = await query.CountAsync(ct);
            var items = await query.OrderByDescending(m => m.CreatedAt).Skip(skip).Take(size).ToListAsync(ct);
            return Results.Ok(new PagedResult<MediaDto>(items.Select(m => MediaMapper.ToDto(m, storage)).ToList(), currentPage, size, total));
        });

        return app;
    }
}
