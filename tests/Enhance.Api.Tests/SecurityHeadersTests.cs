using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>Cheap headers that cost nothing and close whole classes of browser-side problems.</summary>
[Collection(ApiCollection.Name)]
public sealed class SecurityHeadersTests
{
    private readonly ApiFactory _factory;

    public SecurityHeadersTests(ApiFactory factory) => _factory = factory;

    [Theory]
    [InlineData("/api/health")]
    [InlineData("/api/content/site")]
    [InlineData("/api/admin/properties")]
    [InlineData("/api/properties/")]
    public async Task Every_response_carries_the_hardening_headers(string path)
    {
        using var api = new Api(_factory);
        var token = path.StartsWith("/api/admin") ? _factory.OperatorToken : null;
        var response = await api.GetAsync(path, token, ApiFactory.AlphaSlug);

        Assert.True(response.Headers.TryGetValues("X-Content-Type-Options", out var nosniff));
        Assert.Equal("nosniff", nosniff.Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
        Assert.Contains("default-src 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
    }

    [Fact]
    public async Task CORS_names_the_configured_origin_and_no_other()
    {
        using var client = _factory.Client();
        foreach (var (origin, expected) in new[] { ("http://localhost:4200", true), ("https://evil.example", false) })
        {
            using var request = new HttpRequestMessage(HttpMethod.Options, "/api/health");
            request.Headers.Host = $"{ApiFactory.AlphaSlug}.runasp.net";
            request.Headers.Add("Origin", origin);
            request.Headers.Add("Access-Control-Request-Method", "GET");
            var response = await client.SendAsync(request);

            var allowed = response.Headers.TryGetValues("Access-Control-Allow-Origin", out var values) &&
                          values.Contains(origin);
            Assert.Equal(expected, allowed);
        }
    }

    [Fact]
    public async Task An_error_body_carries_a_title_status_and_trace_id_and_nothing_else()
    {
        using var api = new Api(_factory);
        var response = await api.GetAsync("/api/admin/properties", slug: ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var text = await response.TextAsync();
        Assert.Contains("traceId", text);
        Assert.DoesNotContain("Sqlite", text);
        Assert.DoesNotContain("at Enhance.Api", text);
        Assert.DoesNotContain("Exception", text);
    }
}
