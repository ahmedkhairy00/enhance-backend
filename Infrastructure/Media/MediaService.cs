using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Infrastructure.Storage;
using Enhance.Api.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Enhance.Api.Infrastructure.Media;

public sealed class MediaService
{
    private readonly AppDbContext _db;
    private readonly IMediaStore _media;
    private readonly ITenantContext _tenant;
    private readonly ImagePipeline _images;
    private readonly FfmpegRunner _ffmpeg;
    private readonly MediaOptions _options;
    private readonly ILogger<MediaService> _log;

    public MediaService(AppDbContext db, IMediaStore media, ITenantContext tenant, ImagePipeline images,
        FfmpegRunner ffmpeg, IOptions<MediaOptions> options, ILogger<MediaService> log)
    {
        _db = db;
        _media = media;
        _tenant = tenant;
        _images = images;
        _ffmpeg = ffmpeg;
        _options = options.Value;
        _log = log;
    }

    public async Task<MediaAsset> UploadAsync(Stream stream, string fileName, string contentType,
        Guid? propertyId, Guid? projectId, bool isCover, CancellationToken ct = default)
    {
        var isVideo = contentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase);
        var asset = new MediaAsset
        {
            Id = Guid.NewGuid(),
            Kind = isVideo ? MediaKind.Video : MediaKind.Image,
            Status = MediaStatus.Processing,
            OriginalFileName = Path.GetFileName(fileName),
            ContentType = contentType,
            PropertyId = propertyId,
            ProjectId = projectId,
            IsCover = isCover
        };

        // One folder per workspace, then per unit or development, so a single ImageKit account serves every workspace
        // and nothing has to know which workspace a file belongs to from its name alone.
        var owner = propertyId.HasValue ? $"properties/{propertyId}" : $"projects/{projectId}";
        var baseKey = $"{_tenant.Slug ?? "workspace"}/{owner}/{asset.Id}";
        var extension = Path.GetExtension(fileName);
        if (string.IsNullOrWhiteSpace(extension)) extension = isVideo ? ".mp4" : ".bin";

        // A video that is stored as sent never needs to sit in memory: it goes through a temp file, so a
        // 200 MB upload costs disk instead of RAM. The host this runs on has 256 MB of it.
        if (isVideo && VideoPassthrough)
        {
            var temp = Path.Combine(Path.GetTempPath(), $"{asset.Id}{extension.ToLowerInvariant()}");
            try
            {
                await using (var file = File.Create(temp))
                    await stream.CopyToAsync(file, ct);

                asset.SizeBytes = new FileInfo(temp).Length;
                // No re-encode happens on this path, so the key keeps the uploaded extension.
                var passthroughKey = $"{baseKey}/original{extension.ToLowerInvariant()}";
                await using (var read = File.OpenRead(temp))
                {
                    var stored = await SaveToStoreAsync(read, passthroughKey, contentType, ct);
                    asset.StorageKey = stored.FilePath;
                    asset.StorageFileId = stored.FileId;
                    asset.StorageUrl = stored.Url;
                }
                asset.Status = MediaStatus.Ready;
                asset.Error = null;
                _log.LogInformation("Stored video {Key} without transcoding", baseKey);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }

            if (asset.IsCover) await ClearOtherCoversAsync(propertyId, projectId, asset.Id, ct);

            _db.MediaAssets.Add(asset);
            await _db.SaveChangesAsync(ct);
            return asset;
        }

        await using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct);
        buffer.Position = 0;

        // Images are re-encoded before anything is written, so the stored original is WebP as well.
        var payload = buffer;
        if (!isVideo)
        {
            payload = await _images.ToWebpAsync(buffer, ct);
            extension = ".webp";
            contentType = "image/webp";
            asset.ContentType = contentType;
        }

        asset.SizeBytes = payload.Length;
        payload.Position = 0;
        var originalKey = $"{baseKey}/original{extension.ToLowerInvariant()}";
        var original = await SaveToStoreAsync(payload, originalKey, contentType, ct);
        asset.StorageKey = original.FilePath;
        asset.StorageFileId = original.FileId;
        asset.StorageUrl = original.Url;

        try
        {
            if (isVideo) await ProcessVideoAsync(asset, payload, baseKey, ct);
            else await ProcessImageAsync(asset, payload, baseKey, ct);

            asset.Status = MediaStatus.Ready;
            asset.Error = null;
        }
        catch (InvalidMediaStorageKeyException)
        {
            throw;
        }
        catch (Exception ex)
        {
            asset.Status = MediaStatus.Failed;
            asset.Error = ex.Message.Length > 900 ? ex.Message[..900] : ex.Message;
            _log.LogError(ex, "Media processing failed for {Key}", baseKey);
        }

        if (!ReferenceEquals(payload, buffer)) await payload.DisposeAsync();

        if (asset.IsCover) await ClearOtherCoversAsync(propertyId, projectId, asset.Id, ct);

        _db.MediaAssets.Add(asset);
        await _db.SaveChangesAsync(ct);
        return asset;
    }

    private async Task ProcessImageAsync(MediaAsset asset, MemoryStream buffer, string baseKey, CancellationToken ct)
    {
        buffer.Position = 0;
        var result = await _images.ProcessAsync(buffer, ct);
        asset.Width = result.Width;
        asset.Height = result.Height;
        asset.Lqip = result.Lqip;

        foreach (var variant in result.Variants)
        {
            var key = $"{baseKey}/{variant.Label}.webp";
            using var content = new MemoryStream(variant.Bytes);
            var stored = await SaveToStoreAsync(content, key, variant.ContentType, ct);
            asset.Variants.Add(new MediaVariant
            {
                MediaAssetId = asset.Id,
                Label = variant.Label,
                StorageKey = stored.FilePath,
                StorageFileId = stored.FileId,
                StorageUrl = stored.Url,
                ContentType = variant.ContentType,
                Width = variant.Width,
                Height = variant.Height,
                SizeBytes = variant.Bytes.LongLength
            });
        }
    }

    private async Task ProcessVideoAsync(MediaAsset asset, MemoryStream buffer, string baseKey, CancellationToken ct)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"{asset.Id}{Path.GetExtension(asset.OriginalFileName)}");
        await File.WriteAllBytesAsync(temp, buffer.ToArray(), ct);
        try
        {
            asset.DurationSeconds = await _ffmpeg.ProbeDurationAsync(temp, ct);

            var posterTemp = Path.Combine(Path.GetTempPath(), $"{asset.Id}-poster.jpg");
            var posterRun = await _ffmpeg.FfmpegAsync(new[]
            {
                "-y", "-ss", "1", "-i", temp, "-frames:v", "1", "-vf", "scale=1600:-2", posterTemp
            }, ct);

            if (posterRun.Success && File.Exists(posterTemp))
            {
                await using var posterStream = File.OpenRead(posterTemp);
                var poster = await _images.ProcessAsync(posterStream, ct);
                asset.Lqip = poster.Lqip;
                asset.Width = poster.Width;
                asset.Height = poster.Height;

                var posterKey = $"{baseKey}/poster.webp";
                var heroVariant = poster.Variants.FirstOrDefault(v => v.Label == "hero") ?? poster.Variants.Last();
                using var posterContent = new MemoryStream(heroVariant.Bytes);
                var storedPosterFile = await SaveToStoreAsync(posterContent, posterKey, heroVariant.ContentType, ct);
                asset.PosterFileId = storedPosterFile.FileId;
                asset.PosterUrl = storedPosterFile.Url;
                asset.PosterKey = posterKey;

                foreach (var variant in poster.Variants)
                {
                    var key = $"{baseKey}/poster-{variant.Label}.webp";
                    using var content = new MemoryStream(variant.Bytes);
                    var storedVariant = await SaveToStoreAsync(content, key, variant.ContentType, ct);
                    asset.Variants.Add(new MediaVariant
                    {
                        MediaAssetId = asset.Id,
                        Label = $"poster-{variant.Label}",
                        StorageKey = storedVariant.FilePath,
                        StorageFileId = storedVariant.FileId,
                        StorageUrl = storedVariant.Url,
                        ContentType = variant.ContentType,
                        Width = variant.Width,
                        Height = variant.Height,
                        SizeBytes = variant.Bytes.LongLength
                    });
                }
            }

            var videoTemp = Path.Combine(Path.GetTempPath(), $"{asset.Id}-720.mp4");
            var transcode = await _ffmpeg.FfmpegAsync(new[]
            {
                "-y", "-i", temp, "-vf", "scale=-2:720", "-c:v", "libx264", "-preset", "veryfast",
                "-crf", "26", "-c:a", "aac", "-b:a", "128k", "-movflags", "+faststart", videoTemp
            }, ct);

            if (!transcode.Success)
                throw new InvalidOperationException($"ffmpeg transcode failed: {Trim(transcode.Error)}");

            var videoKey = $"{baseKey}/720.mp4";
            await using (var videoStream = File.OpenRead(videoTemp))
            {
                var storedVideo = await SaveToStoreAsync(videoStream, videoKey, "video/mp4", ct);
                asset.StorageFileId = storedVideo.FileId;
                asset.StorageUrl = storedVideo.Url;
            }

            asset.Variants.Add(new MediaVariant
            {
                MediaAssetId = asset.Id,
                Label = "720p",
                StorageKey = videoKey,
                ContentType = "video/mp4",
                Width = 1280,
                Height = 720,
                SizeBytes = new FileInfo(videoTemp).Length
            });

            if (File.Exists(posterTemp)) File.Delete(posterTemp);
            if (File.Exists(videoTemp)) File.Delete(videoTemp);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private Task<StoredMedia> SaveToStoreAsync(Stream content, string path, string contentType, CancellationToken ct) =>
        MediaStoreWriter.SaveAsync(_media, content, path, contentType, _log, ct);

    /// <summary>True when videos are stored as uploaded instead of transcoded (Media:VideoMode).</summary>
    public bool VideoPassthrough => _options.VideoMode.Equals("Passthrough", StringComparison.OrdinalIgnoreCase);

    /// <summary>Bytes this workspace keeps in media storage: originals plus every rendition.</summary>
    public async Task<long> WorkspaceBytesAsync(CancellationToken ct = default)
    {
        var originals = await _db.MediaAssets.SumAsync(m => (long?)m.SizeBytes, ct) ?? 0L;
        var renditions = await _db.MediaVariants.SumAsync(v => (long?)v.SizeBytes, ct) ?? 0L;
        return originals + renditions;
    }

    /// <summary>Null when the workspace allowance still has room for <paramref name="incomingBytes"/>.</summary>
    public async Task<string?> QuotaErrorAsync(long incomingBytes, CancellationToken ct = default)
    {
        if (_options.WorkspaceQuotaBytes <= 0) return null;
        var used = await WorkspaceBytesAsync(ct);
        if (used + incomingBytes <= _options.WorkspaceQuotaBytes) return null;
        return $"This workspace keeps {SizeLabel(used)} of media and its allowance is {SizeLabel(_options.WorkspaceQuotaBytes)}. " +
               "Delete some media before uploading more.";
    }

    private static string SizeLabel(long bytes)
    {
        const double mb = 1024d * 1024d;
        return bytes >= 1024L * 1024 * 1024 ? $"{bytes / (mb * 1024):0.#} GB" : $"{bytes / mb:0.#} MB";
    }

    private async Task ClearOtherCoversAsync(Guid? propertyId, Guid? projectId, Guid assetId, CancellationToken ct)
    {
        var others = await _db.MediaAssets
            .Where(m => m.Id != assetId && m.IsCover &&
                        ((propertyId != null && m.PropertyId == propertyId) || (projectId != null && m.ProjectId == projectId)))
            .ToListAsync(ct);
        foreach (var other in others) other.IsCover = false;
    }

    private static string Trim(string value) => value.Length > 300 ? value[^300..] : value;
}
