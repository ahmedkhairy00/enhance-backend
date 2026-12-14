using Enhance.Api.Domain;
using Enhance.Api.Infrastructure.Storage;

namespace Enhance.Api.Features.Media;

public sealed record MediaVariantDto(string Label, int Width, int Height, string Url, string ContentType);

public sealed record MediaDto(
    Guid Id,
    string Kind,
    string Status,
    string? Url,
    string? PosterUrl,
    string? Lqip,
    int? Width,
    int? Height,
    double? DurationSeconds,
    bool IsCover,
    string? Error,
    IReadOnlyList<MediaVariantDto> Variants);

public static class MediaMapper
{
    public static MediaDto ToDto(MediaAsset media, IStorageService storage) => new(
        media.Id,
        media.Kind.ToString().ToLowerInvariant(),
        media.Status.ToString().ToLowerInvariant(),
        MediaAddress.Of(media, storage),
        MediaAddress.Poster(media, storage),
        media.Lqip,
        media.Width,
        media.Height,
        media.DurationSeconds,
        media.IsCover,
        media.Error,
        media.Variants
            .OrderBy(v => v.Width)
            .Select(v => new MediaVariantDto(v.Label, v.Width, v.Height, MediaAddress.Of(v, storage), v.ContentType))
            .ToList());
}
