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
        var path = Path.Combine(_root, key.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(path)) File.Delete(path);
        return Task.CompletedTask;
    }

    public string PublicUrl(string key) =>
        // A row may hold an address instead of a key: a file that ImageKit now serves keeps its own URL, and the row
        // says so. Everything uploaded before that keeps a key and resolves here exactly as it always did.
        key.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? key
            : $"{_options.PublicBaseUrl.TrimEnd('/')}/media/{key.TrimStart('/')}";

    public string RootPath => _root;
}
