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

    public S3StorageService(IOptions<StorageOptions> options)
    {
        _options = options.Value.S3;
        var config = new AmazonS3Config
        {
            ForcePathStyle = _options.ForcePathStyle,
            RegionEndpoint = string.IsNullOrWhiteSpace(_options.Region) || _options.Region == "auto" ? null : RegionEndpoint.GetBySystemName(_options.Region),
            ServiceURL = string.IsNullOrWhiteSpace(_options.ServiceUrl) ? null : _options.ServiceUrl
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

    public string PublicUrl(string key) => $"{_options.PublicBaseUrl.TrimEnd('/')}/{key.TrimStart('/')}";

    public void Dispose() => _client.Dispose();
}
