using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The one upload case the rest of step 9 cannot cover: that size is bounded at all. The limit is configuration
/// (Media:MaxUploadBytes, read through IOptions when the application starts), so this class stands up its own
/// application instance with a small limit and pushes a file past it. It is its own collection with no fixture, which
/// is why it is a separate class: the suite's shared instance cannot be reconfigured for one test, and a test that
/// wants a different instance should be visibly a different thing.
///
/// The shipped default is asserted separately, from the repository's own appsettings.json, so a limit quietly raised in
/// production cannot stay green.
/// </summary>
[Collection(UploadSizeLimitCollection.Name)]
public sealed class UploadSizeLimitTests
{
    private const long SmallLimitBytes = 2 * 1024 * 1024;

    private static string RepositoryFile(string name)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, name);
            if (File.Exists(candidate)) return candidate;
            directory = directory.Parent;
        }
        throw new FileNotFoundException($"{name} was not found above the test assembly");
    }

    [Fact]
    public void The_shipped_upload_limit_is_the_number_somebody_chose()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(RepositoryFile("appsettings.json")));
        var limit = document.RootElement.GetProperty("Media").GetProperty("MaxUploadBytes").GetInt64();
        Assert.Equal(209_715_200, limit);
    }

    [Fact]
    public async Task A_file_past_the_configured_limit_is_refused_by_name_and_nothing_is_stored()
    {
        var previous = Environment.GetEnvironmentVariable("Media__MaxUploadBytes");
        Environment.SetEnvironmentVariable("Media__MaxUploadBytes", SmallLimitBytes.ToString());
        await using var factory = new ApiFactory();
        try
        {
            // Building the host is what reads the setting, so the variable has to be in place until this returns.
            await factory.InitializeAsync();
        }
        finally
        {
            Environment.SetEnvironmentVariable("Media__MaxUploadBytes", previous);
        }

        using var api = new Api(factory);
        var resources = await factory.ResourcesAsync();

        // This instance has nobody else writing to it, so a before-and-after count is safe here in a way it is not in
        // the shared fixture: the seeder's own catalogue is the starting number.
        var before = (await (await api.GetAsync("/api/admin/media?pageSize=1", factory.OperatorToken, ApiFactory.AlphaSlug)).BodyAsync())
            .GetProperty("total").GetInt32();

        // A file past the limit, with the bytes of a real image so the size check is the only thing that can refuse it.
        var bytes = new byte[SmallLimitBytes + 1024];
        bytes[0] = 0x89; bytes[1] = 0x50; bytes[2] = 0x4E; bytes[3] = 0x47;

        using var client = factory.Client();
        using var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes) { Headers = { ContentType = new MediaTypeHeaderValue("image/png") } };
        content.Add(file, "file", "too-large.png");
        content.Add(new StringContent(resources.AlphaPropertyId.ToString()), "propertyId");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/admin/media") { Content = content };
        request.Headers.Host = $"{ApiFactory.AlphaSlug}.runasp.net";
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", factory.OperatorToken);

        var refused = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        // The refusal names the limit it hit, in the number somebody configured.
        Assert.Contains("larger than the 2 MB limit", await refused.TextAsync(), StringComparison.OrdinalIgnoreCase);

        // Nothing was stored: the library holds exactly what it held before the refused upload.
        var listed = await api.GetAsync("/api/admin/media?pageSize=1", factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.True(listed.IsSuccessStatusCode, await listed.TextAsync());
        Assert.Equal(before, (await listed.BodyAsync()).GetProperty("total").GetInt32());
    }
}

/// <summary>
/// Its own collection with parallelisation off, so the process-wide <c>Media__MaxUploadBytes</c> this class sets while
/// its second instance starts cannot be inherited by another collection building a host in that window. No fixture:
/// the class still stands up its own application, it just no longer does it beside somebody else's.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class UploadSizeLimitCollection
{
    public const string Name = "upload-size-limit";
}
