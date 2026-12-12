using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Enhance.Api.Infrastructure.Storage;
using Microsoft.Extensions.Options;

namespace Enhance.Api.Infrastructure.Media;

/// <summary>
/// Sends one file to ImageKit and answers the address it now lives at.
///
/// The browser never talks to ImageKit and never holds a key: a file reaches this API first, this class is the only
/// thing that uploads it, and the row stores the address that comes back. When the keys are not set the uploader
/// reports itself disabled and every file stays where it was, so a build with no credentials behaves exactly as it
/// did before ImageKit existed.
/// </summary>
public sealed class ImageKitUploader
{
    private readonly HttpClient _http;
    private readonly StorageOptions _options;
    private readonly ILogger<ImageKitUploader> _log;

    public ImageKitUploader(HttpClient http, IOptions<StorageOptions> options, ILogger<ImageKitUploader> log)
    {
        _http = http;
        _options = options.Value;
        _log = log;
    }

    public bool Enabled => _options.ImageKit.Enabled;

    /// <summary>The address ImageKit answered with, or null when the file did not go (the caller keeps its local copy).</summary>
    public async Task<string?> UploadAsync(Stream content, string fileName, string contentType, string folder, CancellationToken ct = default)
    {
        if (!Enabled) return null;
        try
        {
            using var body = new MultipartFormDataContent();
            var file = new StreamContent(content);
            file.Headers.ContentType = new MediaTypeHeaderValue(string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType);
            body.Add(file, "file", Path.GetFileName(fileName));
            body.Add(new StringContent(fileName), "fileName");
            body.Add(new StringContent(folder.Trim('/')), "folder");

            using var request = new HttpRequestMessage(HttpMethod.Post, _options.ImageKit.UploadEndpoint) { Content = body };
            // ImageKit's upload API takes the private key as the basic-auth user name with an empty password.
            var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_options.ImageKit.PrivateKey}:"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);

            using var response = await _http.SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                _log.LogWarning("ImageKit refused {File}: {Status} {Body}", fileName, (int)response.StatusCode,
                    text.Length > 400 ? text[..400] : text);
                return null;
            }

            using var json = JsonDocument.Parse(text);
            var url = json.RootElement.TryGetProperty("url", out var u) ? u.GetString() : null;
            return string.IsNullOrWhiteSpace(url) ? null : url;
        }
        catch (Exception ex)
        {
            // A failed ImageKit upload must not lose the file: the local copy is already saved and the row keeps its
            // key, so the picture still works and the next upload can try again.
            _log.LogWarning(ex, "ImageKit upload failed for {File}", fileName);
            return null;
        }
    }
}
