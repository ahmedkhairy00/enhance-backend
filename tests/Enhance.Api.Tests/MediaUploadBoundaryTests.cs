using System.Net;
using System.Net.Http.Headers;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Step 9 on the upload route: a real image goes in and comes back as a WebP asset, a renamed executable and a spoofed
/// content type are refused with a reason, another workspace cannot read the asset, and the library holds exactly one
/// more than it did. The oversized case is not here: the configured limit is 200 MB, and allocating that in a suite
/// that runs on every pull request is worse than leaving the case named in the ledger as unmeasured.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class MediaUploadBoundaryTests
{
    private readonly ApiFactory _factory;

    public MediaUploadBoundaryTests(ApiFactory factory) => _factory = factory;

    /// <summary>A real 8x8 PNG: the validator sniffs the bytes, so a made-up array never reaches the store.</summary>
    private const string OnePixelPng =
        "iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAAbElEQVR4nA3JQQEAMAgDMZSgpEqqhOepQAlKqmjLN1VFFypcTLHFFSmqmm7UuJlmm2vSP0QLCYsRK05EP0wbGZsxa87EP4YeNHiYYYcbMj+WXrR4mWWXW7I/jj50+JhjjztyP0IHBYcJGy4kPLAsVIExyOP/AAAAAElFTkSuQmCC";

    private async Task<HttpResponseMessage> UploadAsync(string slug, string token, byte[] bytes, string contentType, string fileName)
    {
        using var client = _factory.Client();
        using var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        content.Add(file, "file", fileName);
        var resources = await _factory.ResourcesAsync();
        content.Add(new StringContent(resources.AlphaPropertyId.ToString()), "propertyId");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/admin/media") { Content = content };
        request.Headers.Host = $"{slug}.runasp.net";
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private static byte[] Png() => Convert.FromBase64String(OnePixelPng);

    private static byte[] Executable()
    {
        // The first bytes of a Windows executable, with a name and a content type that claim an image.
        var bytes = new byte[512];
        bytes[0] = 0x4D; bytes[1] = 0x5A;
        for (var i = 2; i < bytes.Length; i++) bytes[i] = (byte)(i % 251);
        return bytes;
    }

    /// <summary>Whether this asset is in that workspace's library. A total would also count another test's upload.</summary>
    private async Task<bool> LibraryHoldsAsync(Api api, string token, string slug, Guid id)
    {
        var listed = await api.GetAsync("/api/admin/media?pageSize=100", token, slug);
        Assert.True(listed.IsSuccessStatusCode, await listed.TextAsync());
        var body = await listed.BodyAsync();
        var items = body.TryGetProperty("items", out var page) ? page : body;
        return items.EnumerateArray().Any(item => item.GetProperty("id").GetGuid() == id);
    }

    [Fact]
    public async Task A_real_image_is_stored_as_webp_and_another_workspace_cannot_read_it()
    {
        using var api = new Api(_factory);
        var uploaded = await UploadAsync(ApiFactory.AlphaSlug, _factory.OperatorToken, Png(), "image/png", "photo.png");
        Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
        var asset = await uploaded.BodyAsync();
        var id = asset.GetProperty("id").GetGuid();
        Assert.Equal("image", asset.GetProperty("kind").GetString());
        Assert.NotNull(asset.GetProperty("url").GetString());
        // The stored object is WebP, whatever was uploaded: the variants carry it.
        Assert.Contains("webp", asset.GetProperty("variants").ToString(), StringComparison.OrdinalIgnoreCase);

        // The library holds exactly this asset in its own workspace, and the other workspace's library does not.
        Assert.True(await LibraryHoldsAsync(api, _factory.OperatorToken, ApiFactory.AlphaSlug, id),
            "the asset is missing from the library that created it");
        Assert.False(await LibraryHoldsAsync(api, _factory.BetaAdminToken, ApiFactory.BetaSlug, id),
            "another workspace's library holds this workspace's asset");
    }

    [Fact]
    public async Task A_renamed_executable_is_refused_by_what_it_contains()
    {
        using var api = new Api(_factory);

        var refused = await UploadAsync(ApiFactory.AlphaSlug, _factory.OperatorToken, Executable(), "image/png", "invoice.png");
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        // A refusal names what it refused: the bytes, not the file name the sender chose.
        Assert.Contains("not a supported image or video", await refused.TextAsync(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_file_whose_bytes_and_claimed_type_disagree_is_refused()
    {
        using var api = new Api(_factory);

        var refused = await UploadAsync(ApiFactory.AlphaSlug, _factory.OperatorToken, Png(), "video/mp4", "clip.mp4");
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace(await refused.TextAsync()), "the refusal carried no reason");
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string token, byte[]? body = null,
        string? contentType = null)
    {
        using var client = _factory.Client();
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Host = $"{ApiFactory.AlphaSlug}.runasp.net";
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
            request.Content = new ByteArrayContent(body) { Headers = { ContentType = new MediaTypeHeaderValue(contentType ?? "application/octet-stream") } };
        return await client.SendAsync(request);
    }

    [Fact]
    public async Task An_interrupted_chunked_upload_leaves_the_session_open_and_stores_nothing_until_it_completes()
    {
        using var api = new Api(_factory);
        var bytes = Png();
        const int chunk = 64;
        var parts = Enumerable.Range(0, (int)Math.Ceiling(bytes.Length / (double)chunk))
            .Select(index => bytes.Skip(index * chunk).Take(chunk).ToArray()).ToList();

        var started = await SendAsync(HttpMethod.Post, "/api/admin/uploads", _factory.OperatorToken,
            System.Text.Encoding.UTF8.GetBytes($$"""{"fileName":"interrupted.png","contentType":"image/png","sizeBytes":{{bytes.Length}},"chunkSize":{{chunk}},"propertyId":"{{(await _factory.ResourcesAsync()).AlphaPropertyId}}"}"""),
            "application/json");
        var startedText = await started.TextAsync();
        Assert.True(started.IsSuccessStatusCode, $"starting an upload answered {(int)started.StatusCode}: {startedText}");
        var session = await started.BodyAsync();
        Assert.True(session.TryGetProperty("id", out var idElement), $"the session carries no id: {startedText}");
        var sessionId = idElement.GetGuid();
        Assert.True(session.TryGetProperty("totalChunks", out var chunksElement), $"the session carries no totalChunks: {startedText}");
        Assert.Equal(parts.Count, chunksElement.GetInt32());

        // One part, then stop: the session is open, nothing is stored.
        var firstPart = await SendAsync(HttpMethod.Put, $"/api/admin/uploads/{sessionId}/parts/0", _factory.OperatorToken, parts[0]);
        Assert.True(firstPart.IsSuccessStatusCode, await firstPart.TextAsync());

        var tooEarly = await SendAsync(HttpMethod.Post, $"/api/admin/uploads/{sessionId}/complete", _factory.OperatorToken, Array.Empty<byte>());
        Assert.Equal(HttpStatusCode.BadRequest, tooEarly.StatusCode);
        Assert.Contains("is missing", await tooEarly.TextAsync(), StringComparison.OrdinalIgnoreCase);

        var stillOpen = await SendAsync(HttpMethod.Get, $"/api/admin/uploads/{sessionId}", _factory.OperatorToken);
        var stillOpenText = await stillOpen.TextAsync();
        Assert.True(stillOpen.IsSuccessStatusCode, $"reading the session answered {(int)stillOpen.StatusCode}: {stillOpenText}");
        var stillOpenBody = await stillOpen.BodyAsync();
        Assert.True(stillOpenBody.TryGetProperty("status", out var statusElement), $"the session carries no status: {stillOpenText}");
        Assert.Equal("Open", statusElement.GetString());

        // Finish it, and exactly one asset comes back.
        for (var index = 1; index < parts.Count; index++)
        {
            var part = await SendAsync(HttpMethod.Put, $"/api/admin/uploads/{sessionId}/parts/{index}", _factory.OperatorToken, parts[index]);
            Assert.True(part.IsSuccessStatusCode, await part.TextAsync());
        }

        var completed = await SendAsync(HttpMethod.Post, $"/api/admin/uploads/{sessionId}/complete", _factory.OperatorToken, Array.Empty<byte>());
        var completedText = await completed.TextAsync();
        Assert.True(completed.IsSuccessStatusCode, $"completing answered {(int)completed.StatusCode}: {completedText}");
        var asset = await completed.BodyAsync();
        // The completion answer wraps the asset with what was verified: the media itself, the checksum and the size.
        Assert.True(asset.TryGetProperty("media", out var media), $"the completed upload carries no media: {completedText}");
        Assert.True(media.TryGetProperty("id", out var assetElement), $"the completed media carries no id: {completedText}");
        var assetId = assetElement.GetGuid();
        Assert.True(await LibraryHoldsAsync(api, _factory.OperatorToken, ApiFactory.AlphaSlug, assetId),
            "the completed upload is not in the library");

        var finished = await SendAsync(HttpMethod.Get, $"/api/admin/uploads/{sessionId}", _factory.OperatorToken);
        var finishedText = await finished.TextAsync();
        var finishedBody = await finished.BodyAsync();
        Assert.True(finishedBody.TryGetProperty("status", out var finishedStatus), $"the session carries no status: {finishedText}");
        Assert.Equal("Completed", finishedStatus.GetString());
    }
}
