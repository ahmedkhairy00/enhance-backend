using Microsoft.Extensions.Options;

namespace Enhance.Api.Infrastructure.Storage;

/// <summary>
/// Development's store: the host's own disk, served by the /media static route. It keeps the layout it always had, so a
/// database seeded before this interface existed still finds its files, and it needs no credentials.
/// </summary>
public sealed class LocalMediaStore : IMediaStore
{
    private readonly StorageOptions _options;

    public LocalMediaStore(IOptions<StorageOptions> options) => _options = options.Value;

    public string Name => "Local";

    public async Task<StoredMedia> SaveAsync(Stream content, string path, string contentType, CancellationToken ct = default)
    {
        var full = Path.GetFullPath(Path.Combine(_options.LocalRoot, path));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await using var file = File.Create(full);
        await content.CopyToAsync(file, ct);
        return new StoredMedia(path, Url(path), null);
    }

    public Task DeleteAsync(string? fileId, string path, CancellationToken ct = default)
    {
        var full = Path.GetFullPath(Path.Combine(_options.LocalRoot, path));
        if (File.Exists(full)) File.Delete(full);
        return Task.CompletedTask;
    }

    public string Url(string path) => $"{_options.PublicBaseUrl.TrimEnd('/')}/media/{path.TrimStart('/')}";
}
