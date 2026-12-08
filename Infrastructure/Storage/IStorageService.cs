namespace Enhance.Api.Infrastructure.Storage;

public interface IStorageService
{
    string Provider { get; }
    Task<string> SaveAsync(Stream content, string key, string contentType, CancellationToken ct = default);
    Task<byte[]?> ReadAsync(string key, CancellationToken ct = default);
    Task DeleteAsync(string key, CancellationToken ct = default);
    string PublicUrl(string key);
}
