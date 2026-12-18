using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Infrastructure;
using Enhance.Api.Infrastructure.Media;
using Enhance.Api.Infrastructure.Storage;
using Enhance.Api.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Security.Claims;
using System.Security.Cryptography;

namespace Enhance.Api.Features.Media;

public sealed record InitUploadRequest(string FileName, string ContentType, long SizeBytes, int? ChunkSize,
    string? Checksum, Guid? PropertyId, Guid? ProjectId, bool? IsCover, int? SortOrder);

public sealed record UploadSessionDto(Guid Id, string FileName, string ContentType, long SizeBytes, int ChunkSize,
    int TotalChunks, int[] ReceivedChunks, string Status, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);

public static class ChunkedUploadEndpoints
{
    /// <summary>
    /// An upload session belongs to the person who opened it. Its parts are a file they have not finished sending,
    /// so another member of the workspace has no business reading it, writing into it, finishing it or throwing it
    /// away. A manager may, because they can already see the workspace's media. The answer is the same 404 an
    /// unknown id gets, so the route does not tell a stranger that somebody else's session exists.
    /// </summary>
    private static bool MayUse(ClaimsPrincipal principal, UploadSession session)
    {
        if (principal.IsInRole("Admin") || principal.IsInRole("Manager")) return true;
        var me = Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;
        return session.UserId is { } owner && owner == me;
    }

    private const int DefaultChunkSize = 10 * 1024 * 1024;
    private const int MaxChunkSize = 64 * 1024 * 1024;

    private static string SessionDirectory(MediaOptions options, Guid tenantId, Guid sessionId) =>
        Path.Combine(options.UploadTempPath, tenantId.ToString("N"), sessionId.ToString("N"));

    private static UploadSessionDto ToDto(UploadSession session, MediaOptions options)
    {
        var directory = SessionDirectory(options, session.TenantId, session.Id);
        var received = Directory.Exists(directory)
            ? Directory.GetFiles(directory, "*.part")
                .Select(path => int.TryParse(Path.GetFileNameWithoutExtension(path), out var index) ? index : -1)
                .Where(index => index >= 0).OrderBy(index => index).ToArray()
            : Array.Empty<int>();

        return new UploadSessionDto(session.Id, session.FileName, session.ContentType, session.SizeBytes,
            session.ChunkSize, session.TotalChunks, received, session.Status.ToString(),
            session.CreatedAt, session.UpdatedAt.AddHours(24));
    }

    public static IEndpointRouteBuilder MapChunkedUploadEndpoints(this IEndpointRouteBuilder app)
    {
        // The upload pipeline behind the library, so it answers to the same people the library does.
        var uploads = app.MapGroup("/admin/uploads").WithTags("Admin: Uploads").RequireAuthorization("Manager");

        // 1. Start a session. The client sends the size and the content type it believes it has.
        uploads.MapPost("/", async (InitUploadRequest request, AppDbContext db, ITenantContext tenant, MediaService mediaService,
            IOptions<MediaOptions> options, ClaimsPrincipal principal,
            Enhance.Api.Infrastructure.Subscriptions.EntitlementService entitlements, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.FileName)) return ApiResults.BadRequest("fileName is required.");
            if (request.SizeBytes <= 0) return ApiResults.BadRequest("sizeBytes must be greater than zero.");
            if (request.SizeBytes > options.Value.MaxUploadBytes)
                return ApiResults.BadRequest($"The file is larger than the {options.Value.MaxUploadBytes / (1024 * 1024)} MB limit.");

            var contentType = request.ContentType ?? string.Empty;
            if (mediaService.VideoPassthrough && contentType.Equals("video/quicktime", StringComparison.OrdinalIgnoreCase))
                return ApiResults.BadRequest("Send MP4 or WebM video. Videos are stored as uploaded, and .mov does not play in Chrome or Firefox.");

            // Two ceilings, both real: the workspace quota the operator configured, and the storage the plan sells.
            var quotaError = await mediaService.QuotaErrorAsync(request.SizeBytes, ct);
            if (quotaError is not null) return ApiResults.Conflict(quotaError);
            var storageLimit = await entitlements.DenyReasonAsync(
                Enhance.Api.Infrastructure.Subscriptions.PlanLimit.StorageMb,
                (int)Math.Ceiling(request.SizeBytes / 1048576.0), ct);
            if (storageLimit is not null) return ApiResults.Forbidden(storageLimit);

            var chunkSize = request.ChunkSize is > 0 ? Math.Min(request.ChunkSize.Value, MaxChunkSize) : DefaultChunkSize;
            var totalChunks = (int)Math.Ceiling(request.SizeBytes / (double)chunkSize);

            var session = new UploadSession
            {
                TenantId = tenant.TenantId,
                UserId = Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var userId) ? userId : null,
                FileName = Path.GetFileName(request.FileName),
                ContentType = request.ContentType ?? string.Empty,
                SizeBytes = request.SizeBytes,
                ChunkSize = chunkSize,
                TotalChunks = totalChunks,
                Checksum = request.Checksum?.ToLowerInvariant(),
                PropertyId = request.PropertyId,
                ProjectId = request.ProjectId,
                IsCover = request.IsCover ?? false,
                SortOrder = request.SortOrder ?? 0
            };

            db.UploadSessions.Add(session);
            await db.SaveChangesAsync(ct);

            Directory.CreateDirectory(SessionDirectory(options.Value, session.TenantId, session.Id));
            return Results.Ok(ToDto(session, options.Value));
        })
        .WithName("StartUpload");

        // 2. Ask where to resume: which parts the server already holds.
        uploads.MapGet("/{id:guid}", async (Guid id, AppDbContext db, ClaimsPrincipal principal, IOptions<MediaOptions> options, CancellationToken ct) =>
        {
            var session = await db.UploadSessions.FirstOrDefaultAsync(s => s.Id == id, ct);
            if (session is null || !MayUse(principal, session)) return ApiResults.NotFound("Upload session not found.");
            return Results.Ok(ToDto(session, options.Value));
        })
        .WithName("GetUploadSession");

        // 3. One part at a time, raw bytes in the body. Re-sending a part overwrites it, so a retry is safe.
        uploads.MapPut("/{id:guid}/parts/{index:int}", async (Guid id, int index, HttpContext http, AppDbContext db,
            ClaimsPrincipal principal, IOptions<MediaOptions> options, CancellationToken ct) =>
        {
            var session = await db.UploadSessions.FirstOrDefaultAsync(s => s.Id == id, ct);
            if (session is null || !MayUse(principal, session)) return ApiResults.NotFound("Upload session not found.");
            if (session.Status != UploadSessionStatus.Open) return ApiResults.Conflict($"This session is {session.Status}.");
            if (index < 0 || index >= session.TotalChunks) return ApiResults.BadRequest($"Part {index} is outside 0..{session.TotalChunks - 1}.");

            var directory = SessionDirectory(options.Value, session.TenantId, session.Id);
            Directory.CreateDirectory(directory);
            var partPath = Path.Combine(directory, $"{index}.part");

            await using (var target = File.Create(partPath))
                await http.Request.Body.CopyToAsync(target, ct);

            session.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);

            return Results.Ok(ToDto(session, options.Value));
        })
        .WithName("PutUploadPart");

        // 4. Reassemble, verify the checksum, then validate the real file type before it is accepted.
        uploads.MapPost("/{id:guid}/complete", async (Guid id, AppDbContext db, ITenantContext tenant, MediaService mediaService,
            IStorageService storage, IOptions<MediaOptions> options, ClaimsPrincipal principal, CancellationToken ct) =>
        {
            var session = await db.UploadSessions.FirstOrDefaultAsync(s => s.Id == id, ct);
            if (session is null || !MayUse(principal, session)) return ApiResults.NotFound("Upload session not found.");
            if (session.Status != UploadSessionStatus.Open) return ApiResults.Conflict($"This session is {session.Status}.");

            var directory = SessionDirectory(options.Value, session.TenantId, session.Id);
            for (var index = 0; index < session.TotalChunks; index++)
                if (!File.Exists(Path.Combine(directory, $"{index}.part")))
                    return ApiResults.BadRequest($"Part {index} is missing. Upload it and try again.");

            var assembledPath = Path.Combine(directory, "assembled.bin");
            string hash;
            await using (var output = File.Create(assembledPath))
            using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[81920];
                for (var index = 0; index < session.TotalChunks; index++)
                {
                    await using var part = File.OpenRead(Path.Combine(directory, $"{index}.part"));
                    int read;
                    while ((read = await part.ReadAsync(buffer, ct)) > 0)
                    {
                        sha.AppendData(buffer, 0, read);
                        await output.WriteAsync(buffer.AsMemory(0, read), ct);
                    }
                }
                hash = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            }

            if (!string.IsNullOrWhiteSpace(session.Checksum) &&
                !string.Equals(hash, session.Checksum, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(assembledPath);
                return ApiResults.BadRequest($"The assembled file does not match the checksum. Sent {session.Checksum}, got {hash}.");
            }

            await using var stream = File.OpenRead(assembledPath);
            var validationError = await FileTypeValidator.ValidateAsync(stream, session.ContentType, ct);
            if (validationError is not null)
            {
                stream.Dispose();
                File.Delete(assembledPath);
                return ApiResults.BadRequest(validationError);
            }

            stream.Position = 0;
            var quotaError = await mediaService.QuotaErrorAsync(session.SizeBytes, ct);
            if (quotaError is not null)
            {
                stream.Dispose();
                File.Delete(assembledPath);
                return ApiResults.Conflict(quotaError);
            }

            MediaAsset asset;
            try
            {
                asset = await mediaService.UploadAsync(stream, session.FileName, session.ContentType,
                    session.PropertyId, session.ProjectId, session.IsCover, ct);
            }
            catch (InvalidMediaStorageKeyException ex)
            {
                return new FieldErrors().Custom("file", true, ex.Message).Problem();
            }
            asset.SortOrder = session.SortOrder;
            session.Status = UploadSessionStatus.Completed;
            session.MediaAssetId = asset.Id;
            session.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);

            try { Directory.Delete(directory, true); } catch (IOException) { }

            return Results.Ok(new { media = MediaMapper.ToDto(asset, storage), checksum = hash, sizeBytes = new FileInfo(assembledPath).Exists ? session.SizeBytes : session.SizeBytes });
        })
        .WithName("CompleteUpload");

        uploads.MapDelete("/{id:guid}", async (Guid id, AppDbContext db, ClaimsPrincipal principal, IOptions<MediaOptions> options, CancellationToken ct) =>
        {
            var session = await db.UploadSessions.FirstOrDefaultAsync(s => s.Id == id, ct);
            if (session is null || !MayUse(principal, session)) return ApiResults.NotFound("Upload session not found.");

            var directory = SessionDirectory(options.Value, session.TenantId, session.Id);
            try { if (Directory.Exists(directory)) Directory.Delete(directory, true); } catch (IOException) { }

            session.Status = UploadSessionStatus.Aborted;
            session.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        })
        .WithName("AbortUpload");

        return app;
    }
}
