namespace Enhance.Api.Infrastructure.Storage;

/// <summary>Where a stored file ended up: the path inside the store, the address a browser reads it from, and the
/// store's own id for it when the store has one (ImageKit does, a local disk does not).</summary>
public sealed record StoredMedia(string FilePath, string Url, string? FileId);

/// <summary>
/// The media files themselves, behind one interface so the pipeline above it does not know which store is in use.
/// Development writes to the host's disk and serves it from /media; QA and production stream to ImageKit. The
/// conversion code above this never changes: it hands over bytes and a path, and gets back where the file lives.
///
/// A path is store-relative and carries the workspace: <c>{tenantSlug}/properties/{id}/{assetId}/original.webp</c>.
/// That is what the media row stores, so a row means the same thing in every store and the URL can be rebuilt from it.
/// </summary>
public interface IMediaStore
{
    /// <summary>The store's name, for the health line and the log.</summary>
    string Name { get; }

    Task<StoredMedia> SaveAsync(Stream content, string path, string contentType, CancellationToken ct = default);

    /// <summary>Removes a file. <paramref name="fileId"/> is what a store that names its own files needs; a local disk
    /// ignores it and deletes by path.</summary>
    Task DeleteAsync(string? fileId, string path, CancellationToken ct = default);

    /// <summary>The address this store serves that path from.</summary>
    string Url(string path);
}
