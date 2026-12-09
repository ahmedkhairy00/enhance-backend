using System.Net;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Two guarantees over the whole surface, held for every route rather than a sample of them:
/// the manifest lists everything the API exposes, and every route that needs a token refuses a caller without one.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class RouteCoverageTests
{
    private readonly ApiFactory _factory;

    public RouteCoverageTests(ApiFactory factory) => _factory = factory;

    private static string Normalize(string template) => "/" + template.Trim('/');

    [Fact]
    public void Every_endpoint_is_in_the_manifest()
    {
        var source = _factory.Services.GetRequiredService<EndpointDataSource>();
        var exposed = new List<string>();
        foreach (var endpoint in source.Endpoints.OfType<RouteEndpoint>())
        {
            var pattern = Normalize(endpoint.RoutePattern.RawText ?? string.Empty);
            if (!pattern.StartsWith("/api")) continue;
            var methods = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods;
            if (methods is null || methods.Count == 0)
            {
                exposed.Add($"* {pattern}");
                continue;
            }
            exposed.AddRange(methods.Select(m => $"{m} {pattern}"));
        }

        var covered = RouteManifest.All.Select(r => $"{r.Method} {Normalize(r.Template)}").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = exposed.Where(e => !covered.Contains(e)).OrderBy(e => e).ToList();
        Assert.True(missing.Count == 0,
            "These endpoints are exposed but not in RouteManifest, so nothing tests them:\n  " + string.Join("\n  ", missing));

        var stale = covered.Where(c => !exposed.Contains(c, StringComparer.OrdinalIgnoreCase)).OrderBy(c => c).ToList();
        Assert.True(stale.Count == 0,
            "These manifest rows no longer exist in the API:\n  " + string.Join("\n  ", stale));
    }

    public static TheoryData<string, string, string> ProtectedRoutes()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var route in RouteManifest.All.Where(r => r.Auth != Auth.Anonymous))
            data.Add(route.Method, route.Sample, $"{route.Method} {route.Template} ({route.Auth})");
        return data;
    }

    [Theory]
    [MemberData(nameof(ProtectedRoutes))]
    public async Task A_caller_with_no_token_is_refused(string method, string path, string label)
    {
        using var api = new Api(_factory);
        var response = await api.SendAsync(new HttpMethod(method), path);
        Assert.True(response.StatusCode == HttpStatusCode.Unauthorized,
            $"{label} answered {(int)response.StatusCode} for an anonymous caller, expected 401.");
    }

    public static TheoryData<string, string, string> PublicRoutes()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var route in RouteManifest.All.Where(r => r.Auth == Auth.Anonymous))
            data.Add(route.Method, route.Sample, $"{route.Method} {route.Template}");
        return data;
    }

    [Theory]
    [MemberData(nameof(PublicRoutes))]
    public async Task A_public_route_answers_without_a_token(string method, string path, string label)
    {
        using var api = new Api(_factory);
        var response = await api.SendAsync(new HttpMethod(method), path, slug: ApiFactory.AlphaSlug);
        Assert.True(response.StatusCode != HttpStatusCode.Unauthorized,
            $"{label} answered 401 without a token, so it is not actually public.");
        Assert.True(response.StatusCode != HttpStatusCode.InternalServerError,
            $"{label} answered 500: {(await response.TextAsync())}");
    }
}
