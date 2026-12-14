using Enhance.Api.Domain;

namespace Enhance.Api.Infrastructure.Storage;

/// <summary>
/// The address a stored picture is read from.
///
/// A row written since the media store moved carries the address itself, because the store holding the bytes is the
/// only thing that knows where they are served from. A row written before the move carries only the path, and resolves
/// through <see cref="IStorageService"/> exactly as it always did. The fallback is not a nicety: every picture uploaded
/// before the move has no address of its own, and those must keep working after the store changes.
/// </summary>
public static class MediaAddress
{
    /// <summary>The address of a media asset, or null when there is no asset.</summary>
    public static string? Of(MediaAsset? media, IStorageService storage) =>
        media is null ? null
        : !string.IsNullOrWhiteSpace(media.StorageUrl) ? media.StorageUrl.Trim()
        : storage.PublicUrl(media.StorageKey);

    /// <summary>The address of a video's poster frame, or null when the asset has none.</summary>
    public static string? Poster(MediaAsset? media, IStorageService storage)
    {
        if (media is null) return null;
        if (!string.IsNullOrWhiteSpace(media.PosterUrl)) return media.PosterUrl.Trim();
        return string.IsNullOrWhiteSpace(media.PosterKey) ? null : storage.PublicUrl(media.PosterKey);
    }

    /// <summary>The address of one variant of a picture.</summary>
    public static string Of(MediaVariant variant, IStorageService storage) =>
        !string.IsNullOrWhiteSpace(variant.StorageUrl) ? variant.StorageUrl.Trim()
        : storage.PublicUrl(variant.StorageKey);
}
