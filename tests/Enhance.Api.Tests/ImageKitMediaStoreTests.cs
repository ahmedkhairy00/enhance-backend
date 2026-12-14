using System.Net;
using System.Text;
using Enhance.Api.Infrastructure;
using Enhance.Api.Infrastructure.Storage;
using Microsoft.Extensions.Options;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The ImageKit store, proved against a fake HTTP handler so the upload, delete and failure paths are exercised without
/// a real key. What matters here is what leaves the process and what comes back: the two calls ImageKit exposes, the
/// fields the media row is built from, and a refusal that names the setting rather than quietly writing to disk.
/// </summary>
public sealed class ImageKitMediaStoreTests
{
    private sealed class Recorder : HttpMessageHandler
    {
        public HttpRequestMessage? Last { get; private set; }
        public string? LastBody { get; private set; }
        public List<string> Calls { get; } = new();

        private readonly HttpStatusCode _status;
        private readonly string _response;

        public Recorder(HttpStatusCode status, string response)
        {
            _status = status;
            _response = response;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Last = request;
            Calls.Add($"{request.Method} {request.RequestUri}");
            if (request.Content is not null) LastBody = await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(_status)
            {
                Content = new StringContent(_response, Encoding.UTF8, "application/json")
            };
        }
    }

    private static ImageKitMediaStore Store(Recorder recorder, string privateKey = "private_test_key") =>
        new(new HttpClient(recorder),
            Options.Create(new ImageKitOptions
            {
                UrlEndpoint = "https://ik.imagekit.io/lhzdndsnw",
                PublicKey = "public_test_key",
                PrivateKey = privateKey
            }));

    [Fact]
    public async Task A_key_pasted_from_a_panel_is_trimmed_before_it_is_sent()
    {
        var recorder = new Recorder(HttpStatusCode.OK,
            """{"fileId":"file_abc","filePath":"/enahnce/properties/1/2/original.webp","url":"https://ik.imagekit.io/lhzdndsnw/enahnce/properties/1/2/original.webp"}""");
        // Exactly what a panel hands over: the quotes it showed the value in, and the newline that came with the copy.
        // Both end up inside the base64 if they are not trimmed, and the 401 that follows reads like a wrong key.
        var store = Store(recorder, privateKey: "\"private_test_key\"\n");

        using var content = new MemoryStream(Encoding.UTF8.GetBytes("webp-bytes"));
        await store.SaveAsync(content, "enahnce/properties/1/2/original.webp", "image/webp");

        var auth = recorder.Last!.Headers.Authorization;
        Assert.Equal("Basic", auth!.Scheme);
        Assert.Equal(Convert.ToBase64String(Encoding.UTF8.GetBytes("private_test_key:")), auth.Parameter);
    }

    [Fact]
    public async Task An_upload_sends_the_bytes_under_the_path_the_row_will_store()
    {
        var recorder = new Recorder(HttpStatusCode.OK,
            """{"fileId":"file_abc","filePath":"/enahnce/properties/1/2/original.webp","url":"https://ik.imagekit.io/lhzdndsnw/enahnce/properties/1/2/original.webp"}""");
        var store = Store(recorder);

        using var content = new MemoryStream(Encoding.UTF8.GetBytes("webp-bytes"));
        var stored = await store.SaveAsync(content, "enahnce/properties/1/2/original.webp", "image/webp");

        Assert.Equal("POST", recorder.Last!.Method.Method);
        Assert.Equal(ImageKitMediaStore.UploadUrl, recorder.Last.RequestUri!.ToString());
        Assert.Equal("Basic", recorder.Last.Headers.Authorization!.Scheme);
        Assert.Contains("name=fileName", recorder.LastBody);
        Assert.Contains("name=folder", recorder.LastBody);
        Assert.Contains("name=useUniqueFileName", recorder.LastBody);
        Assert.Contains("/enahnce/properties/1/2", recorder.LastBody);

        // The row is built from these three, and the address is absolute: a browser reads it from ImageKit.
        Assert.Equal("/enahnce/properties/1/2/original.webp", stored.FilePath);
        Assert.Equal("file_abc", stored.FileId);
        Assert.StartsWith("https://ik.imagekit.io/lhzdndsnw/", stored.Url);
    }

    [Fact]
    public async Task A_delete_names_the_store_id_and_treats_a_missing_file_as_gone()
    {
        var recorder = new Recorder(HttpStatusCode.NotFound, """{"message":"no such file"}""");
        var store = Store(recorder);

        await store.DeleteAsync("file_abc", "enahnce/properties/1/2/original.webp");
        Assert.Equal("DELETE https://api.imagekit.io/v1/files/file_abc", recorder.Calls.Single());

        // A row that predates the move has no id, so there is nothing to delete and nothing to fail on.
        recorder.Calls.Clear();
        await store.DeleteAsync(null, "enahnce/properties/1/2/original.webp");
        Assert.Empty(recorder.Calls);
    }

    [Fact]
    public async Task A_refused_upload_says_what_ImageKit_said()
    {
        var recorder = new Recorder(HttpStatusCode.BadRequest, """{"message":"Invalid private key"}""");
        var store = Store(recorder);

        using var content = new MemoryStream(new byte[] { 1, 2, 3 });
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => store.SaveAsync(content, "enahnce/x/original.webp", "image/webp"));

        Assert.Contains("400", error.Message);
        Assert.Contains("Invalid private key", error.Message);
    }

    [Fact]
    public void A_missing_private_key_is_refused_at_startup_rather_than_falling_back_to_disk()
    {
        var recorder = new Recorder(HttpStatusCode.OK, "{}");
        var error = Assert.Throws<InvalidOperationException>(() => Store(recorder, privateKey: ""));
        Assert.Contains("Storage:ImageKit:PrivateKey", error.Message);
    }

    [Fact]
    public void A_missing_endpoint_is_refused_at_startup()
    {
        var recorder = new Recorder(HttpStatusCode.OK, "{}");
        var error = Assert.Throws<InvalidOperationException>(() =>
            new ImageKitMediaStore(new HttpClient(recorder),
                Options.Create(new ImageKitOptions { PrivateKey = "private_test_key" })));
        Assert.Contains("Storage:ImageKit:UrlEndpoint", error.Message);
    }
}
