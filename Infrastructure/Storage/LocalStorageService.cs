using Microsoft.Extensions.Options;

namespace Enhance.Api.Infrastructure.Storage;

public sealed class LocalStorageService : IStorageService
{
    private readonly string _root;
    private readonly StorageOptions _options;

    public LocalStorageService(IOptions<StorageOptions> options, IWebHostEnvironment env)
    {
        _options = options.Value;
        _root = Path.GetFullPath(Path.Combine(env.ContentRootPath, _options.LocalRoot));
        Directory.CreateDirectory(_root);
    }

    public string Provider => "Local";

    public async Task<string> SaveAsync(Stream content, string key, string contentType, CancellationToken ct = default)
    {
        var path = Path.Combine(_root, key.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var file = File.Create(path);
        await content.CopyToAsync(file, ct);
        return key;
    }

    public async Task<byte[]?> ReadAsync(string key, CancellationToken ct = default)
    {
        var path = Path.Combine(_root, key.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? await File.ReadAllBytesAsync(path, ct) : null;
    }

    public Task DeleteAsync(string key, CancellationToken ct = default)
    {
        // A key is a path under the media root, so a key that climbs out of the root is not a key. Whoever calls this
        // cannot be the guarantee: the delete asks only that the file behind a stored address goes away, and an address
        // is a string some other code wrote. Refusing is a no-op rather than an error, because an upload that has
        // already succeeded must not fail on the cleanup behind it.
        var relative = key.Replace('\\', '/').TrimStart('/');
        if (relative.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Any(segment => segment is "." or ".."))
            return Task.CompletedTask;

        var path = Path.GetFullPath(Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!path.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            return Task.CompletedTask;

        if (File.Exists(path)) File.Delete(path);
        return Task.CompletedTask;
    }

    public string PublicUrl(string key) => $"{_options.PublicBaseUrl.Trim().TrimEnd('/')}/media/{key.TrimStart('/')}";

    public string RootPath => _root;
}
