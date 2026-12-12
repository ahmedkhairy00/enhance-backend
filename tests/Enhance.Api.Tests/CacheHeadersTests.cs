using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// A workspace read is one person's answer at one moment, and a browser that reuses it later shows a manager an owner
/// that has changed. Nothing in this API sets a cache header of its own, so the header has to be set once, for the
/// whole admin surface, rather than on each list route as somebody remembers it.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class CacheHeadersTests
{
    private readonly ApiFactory _factory;

    public CacheHeadersTests(ApiFactory factory) => _factory = factory;

    [Theory]
    [InlineData("/api/admin/leads")]
    [InlineData("/api/admin/users")]
    [InlineData("/api/admin/appointments")]
    public async Task An_admin_read_is_never_stored(string path)
    {
        using var api = new Api(_factory);
        var response = await api.GetAsync(path, _factory.OperatorToken, ApiFactory.AlphaSlug);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.TryGetValues("Cache-Control", out var values), "no Cache-Control on an admin read");
        Assert.Contains("no-store", values!);
    }

    [Fact]
    public async Task A_public_read_is_left_alone()
    {
        using var api = new Api(_factory);
        var response = await api.GetAsync("/api/content/platform/page", null, ApiFactory.AlphaSlug);

        Assert.True(response.IsSuccessStatusCode, await response.TextAsync());
        Assert.False(response.Headers.TryGetValues("Cache-Control", out var values) && values!.Any(v => v.Contains("no-store")),
            "the public page is not an admin read and must keep whatever caching it is given");
    }
}
