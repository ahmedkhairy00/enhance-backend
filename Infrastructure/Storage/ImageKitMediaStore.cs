using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Enhance.Api.Infrastructure.Storage;

/// <summary>
/// QA and production: the bytes live in ImageKit and the database keeps the path, the address and ImageKit's own file
/// id. Upload and delete are the only two calls the pipeline makes, so those are the two this implements.
///
/// The private key is a deployment secret. A missing one is refused when the store is built, naming the setting,
/// because the alternative is worse: an upload that quietly lands on a host's disk, which is wiped on the next deploy.
/// </summary>
public sealed class ImageKitMediaStore : IMediaStore
{
    public const string UploadUrl = "https://upload.imagekit.io/api/v1/files/upload";
    public const string FilesUrl = "https://api.imagekit.io/v1/files";

    private readonly HttpClient _http;
    private readonly ImageKitOptions _options;

    public ImageKitMediaStore(HttpClient http, IOptions<ImageKitOptions> options)
    {
        _options = options.Value;
        // Trimmed before the guards below, so a value that is only whitespace is still refused as missing, and a
        // value that arrived with a newline or quotes is used as the key it actually is.
        _options.TrimPasted();

        if (string.IsNullOrWhiteSpace(_options.PrivateKey))
            throw new InvalidOperationException(
                "Storage:MediaStore is ImageKit but Storage:ImageKit:PrivateKey is empty. Set it in the deployment " +
                "environment; the app will not start against an unconfigured media store.");

        if (string.IsNullOrWhiteSpace(_options.UrlEndpoint))
            throw new InvalidOperationException(
                "Storage:MediaStore is ImageKit but Storage:ImageKit:UrlEndpoint is empty. Set it to the account's " +
                "endpoint, for example https://ik.imagekit.io/<id>; the app will not start against an unconfigured " +
                "media store.");

        _http = http;
        _http.BaseAddress ??= new Uri("https://upload.imagekit.io/");
        var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_options.PrivateKey}:"));
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", basic);
    }

    public string Name => "ImageKit";

    public async Task<StoredMedia> SaveAsync(Stream content, string path, string contentType, CancellationToken ct = default)
    {
        var name = Path.GetFileName(path);
        var folder = "/" + Path.GetDirectoryName(path)?.Replace('\\', '/').Trim('/');

        using var form = new MultipartFormDataContent();
        var file = new StreamContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(file, "file", name);
        form.Add(new StringContent(name), "fileName");
        form.Add(new StringContent(folder), "folder");
        // The path is the identity here: a row stores it, so ImageKit must not invent a different name.
        form.Add(new StringContent("false"), "useUniqueFileName");

        using var response = await _http.PostAsync(UploadUrl, form, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(
                $"ImageKit refused the upload of '{path}' ({(int)response.StatusCode}): {FirstLine(body)}");

        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        var filePath = root.TryGetProperty("filePath", out var fp) ? fp.GetString() : null;
        var url = root.TryGetProperty("url", out var u) ? u.GetString() : null;
        var fileId = root.TryGetProperty("fileId", out var id) ? id.GetString() : null;

        if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(fileId))
            throw new InvalidOperationException(
                $"ImageKit accepted the upload of '{path}' but the answer carried no filePath, url and fileId: {FirstLine(body)}");

        return new StoredMedia(filePath!, url!, fileId);
    }

    public async Task DeleteAsync(string? fileId, string path, CancellationToken ct = default)
    {
        // A row stored before the move has no fileId: there is nothing in ImageKit to remove, and deleting by path
        // would need a lookup this does not do.
        if (string.IsNullOrWhiteSpace(fileId)) return;

        using var response = await _http.DeleteAsync($"{FilesUrl}/{fileId}", ct);
        if (response.IsSuccessStatusCode) return;
        if ((int)response.StatusCode == 404) return;

        var body = await response.Content.ReadAsStringAsync(ct);
        throw new InvalidOperationException(
            $"ImageKit refused to delete '{path}' ({(int)response.StatusCode}): {FirstLine(body)}");
    }

    public string Url(string path) => $"{_options.UrlEndpoint.TrimEnd('/')}/{path.TrimStart('/')}";

    private static string FirstLine(string body)
    {
        var line = body.Split('\n')[0].Trim();
        return line.Length <= 300 ? line : line[..300];
    }
}
