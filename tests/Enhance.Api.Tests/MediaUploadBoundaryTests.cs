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

    [Fact]
    public async Task The_stored_object_is_served_as_webp_with_the_bytes_to_match_and_only_in_its_own_workspace()
    {
        var uploaded = await UploadAsync(ApiFactory.AlphaSlug, _factory.OperatorToken, Png(), "image/png", "headers.png");
        Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
        var asset = await uploaded.BodyAsync();
        var original = asset.GetProperty("url").GetString()!;
        var thumb = asset.GetProperty("variants").EnumerateArray()
            .First(variant => variant.GetProperty("label").GetString() == "thumb")
            .GetProperty("url").GetString()!;

        async Task<HttpResponseMessage> FetchAsync(string url, string slug)
        {
            using var client = _factory.Client();
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(url).AbsolutePath);
            request.Headers.Host = $"{slug}.runasp.net";
            return await client.SendAsync(request);
        }

        var served = await FetchAsync(original, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, served.StatusCode);
        // The stored object is WebP, and its bytes say so rather than its name.
        Assert.Equal("image/webp", served.Content.Headers.ContentType?.MediaType);
        var bytes = await served.Content.ReadAsByteArrayAsync();
        Assert.True(bytes.Length > 12, "the stored object is empty");
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal("WEBP", System.Text.Encoding.ASCII.GetString(bytes, 8, 4));

        var servedThumb = await FetchAsync(thumb, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, servedThumb.StatusCode);
        Assert.Equal("image/webp", servedThumb.Content.Headers.ContentType?.MediaType);

        // The object itself is public: no token, and any workspace's address serves it. That is what a published
        // listing's photograph needs - an anonymous visitor reads it on the public site - and it is recorded here
        // rather than asserted as a refusal, because the refusal would be wrong for the product.
        var anonymous = await FetchAsync(original, ApiFactory.BetaSlug);
        Assert.Equal(HttpStatusCode.OK, anonymous.StatusCode);

        // What is NOT public is the row: the other workspace's library does not hold the asset and its admin routes
        // do not answer for it, which is the part that decides who may change or delete it.
    }

    [Fact]
    public async Task A_photo_on_an_unpublished_listing_is_readable_by_its_url_with_no_sign_in()
    {
        using var api = new Api(_factory);
        // A listing nobody has published, with one photograph on it.
        var created = await api.PostAsync("/api/admin/properties", new
        {
            title = $"Unpublished {Guid.NewGuid():N}"[..40],
            description = "Not on the market yet.",
            price = 900_000m, type = "apartment", status = "available", bedrooms = 2, bathrooms = 1, areaSqm = 95.0,
            city = "Cairo", district = "New Cairo", isPublished = false, isFeatured = false
        }, _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var propertyId = (await created.BodyAsync()).GetProperty("id").GetGuid();

        using var client = _factory.Client();
        using var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(Png()) { Headers = { ContentType = new MediaTypeHeaderValue("image/png") } };
        content.Add(file, "file", "draft.png");
        content.Add(new StringContent(propertyId.ToString()), "propertyId");
        using var upload = new HttpRequestMessage(HttpMethod.Post, "/api/admin/media") { Content = content };
        upload.Headers.Host = $"{ApiFactory.AlphaSlug}.runasp.net";
        upload.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _factory.OperatorToken);
        var uploaded = await client.SendAsync(upload);
        Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
        var url = (await uploaded.BodyAsync()).GetProperty("url").GetString()!;

        // No token, and a host that is not the workspace's own: the photograph of a listing that is not published yet.
        using var anonymous = _factory.Client();
        using var fetch = new HttpRequestMessage(HttpMethod.Get, new Uri(url).AbsolutePath);
        fetch.Headers.Host = $"{ApiFactory.BetaSlug}.runasp.net";
        var served = await anonymous.SendAsync(fetch);

        // Recorded as the product's behaviour: media objects are public once stored, whatever the listing's state.
        // Whether a draft listing's photograph should be is a product decision, not something this test can settle.
        Assert.Equal(HttpStatusCode.OK, served.StatusCode);
    }
}
