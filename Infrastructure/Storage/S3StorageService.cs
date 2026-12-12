using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Options;

namespace Enhance.Api.Infrastructure.Storage;

public sealed class S3StorageService : IStorageService, IDisposable
{
    private readonly AmazonS3Client _client;
    private readonly S3Options _options;
    private readonly string _publicBaseUrl;

    public S3StorageService(IOptions<StorageOptions> options)
    {
        var root = options.Value;
        _options = root.S3;
        // Storage:S3:PublicBaseUrl wins; Storage:PublicBaseUrl is the fallback so one setting covers both providers.
        _publicBaseUrl = string.IsNullOrWhiteSpace(_options.PublicBaseUrl) ? root.PublicBaseUrl : _options.PublicBaseUrl;
        var region = _options.Region?.Trim();
        var autoRegion = string.IsNullOrWhiteSpace(region) || region.Equals("auto", StringComparison.OrdinalIgnoreCase);
        var config = new AmazonS3Config
        {
            ForcePathStyle = _options.ForcePathStyle,
            RegionEndpoint = autoRegion ? null : RegionEndpoint.GetBySystemName(region),
            // Cloudflare R2 wants "auto" in the SigV4 scope when a custom ServiceUrl is used.
            AuthenticationRegion = autoRegion ? "auto" : null,
            ServiceURL = string.IsNullOrWhiteSpace(_options.ServiceUrl) ? null : _options.ServiceUrl.TrimEnd('/')
        };
        var credentials = new BasicAWSCredentials(_options.AccessKey, _options.SecretKey);
        _client = new AmazonS3Client(credentials, config);
    }

    public string Provider => "S3";

    public async Task<string> SaveAsync(Stream content, string key, string contentType, CancellationToken ct = default)
    {
        await _client.PutObjectAsync(new PutObjectRequest
        {
            BucketName = _options.Bucket,
            Key = key,
            InputStream = content,
            ContentType = contentType,
            // Keys are unique per upload, so a stored object never changes and can be cached for long.
            Headers = { CacheControl = "public, max-age=604800" },
            AutoCloseStream = false
        }, ct);
        return key;
    }

    public async Task<byte[]?> ReadAsync(string key, CancellationToken ct = default)
    {
        try
        {
            using var response = await _client.GetObjectAsync(_options.Bucket, key, ct);
            using var ms = new MemoryStream();
            await response.ResponseStream.CopyToAsync(ms, ct);
            return ms.ToArray();
        }
        catch (AmazonS3Exception)
        {
            return null;
        }
    }

    public async Task DeleteAsync(string key, CancellationToken ct = default)
    {
        await _client.DeleteObjectAsync(_options.Bucket, key, ct);
    }

    public string PublicUrl(string key) =>
        key.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? key
            : $"{_publicBaseUrl.TrimEnd('/')}/{key.TrimStart('/')}";

    public void Dispose() => _client.Dispose();
}
