using Microsoft.Extensions.Logging;

namespace Enhance.Api.Infrastructure.Storage;

/// <summary>A persisted storage key is a path, never an address to a separate host.</summary>
public static class MediaStorageKey
{
    public static void EnsureRelative(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidMediaStorageKeyException("The media store returned an empty storage key.");

        // ImageKit's filePath is root-relative (for example, /workspace/projects/id/original.webp),
        // so keep that shape while refusing values such as https://ik.imagekit.io/... that are URLs.
        if (!key.StartsWith("/", StringComparison.Ordinal) &&
            Uri.TryCreate(key, UriKind.Absolute, out _))
            throw new InvalidMediaStorageKeyException("The media store returned an absolute URL as a storage key.");
    }
}

public sealed class InvalidMediaStorageKeyException(string message) : InvalidOperationException(message)
{
}

public static class MediaStoreWriter
{
    public static async Task<StoredMedia> SaveAsync(IMediaStore store, Stream content, string path,
        string contentType, ILogger logger, CancellationToken ct)
    {
        var stored = await store.SaveAsync(content, path, contentType, ct);
        try
        {
            MediaStorageKey.EnsureRelative(stored.FilePath);
        }
        catch (InvalidMediaStorageKeyException)
        {
            // The object was accepted, but a URL in the key would make every later read broken. Remove it while its
            // store id is still available, then refuse to create a database row for it.
            if (!string.IsNullOrWhiteSpace(stored.FileId))
            {
                try { await store.DeleteAsync(stored.FileId, stored.FilePath, ct); }
                catch (Exception cleanupError)
                {
                    logger.LogWarning(cleanupError, "Could not remove media with an invalid storage key");
                }
            }
            throw;
        }
        return stored;
    }
}
