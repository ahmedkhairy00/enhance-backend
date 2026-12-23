using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Enhance.Api.Tests;

/// <summary>
/// One request builder for the whole suite: a token, an optional workspace address, an optional X-Tenant header,
/// and a body. Everything a test needs to say "this person, on this address, with this header, sending this".
/// </summary>
public sealed class Api : IDisposable
{
    private readonly HttpClient _client;
    private readonly ApiFactory _factory;

    /// <summary>
    /// Teams this test made. A team is what switches scoping on for a whole workspace, so a test that leaves one
    /// behind would change every later test's answer: disposal removes them, and the workspace is back to one team.
    /// </summary>
    private readonly List<(Guid Id, string Token, string Slug)> _teams = new();

    public Api(ApiFactory factory)
    {
        _factory = factory;
        _client = factory.Client();
    }

    /// <summary>Remember a team so it is removed when the test ends, whatever the test did with it.</summary>
    public void TrackTeam(Guid id, string? token = null, string? slug = null) =>
        _teams.Add((id, token ?? _factory.OperatorToken, slug ?? ApiFactory.AlphaSlug));

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null,
        string? token = null, string? slug = null, string? tenantHeader = null, bool addressOnly = false)
    {
        using var request = new HttpRequestMessage(method, path);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        // A request that names neither an address nor a header names no workspace, and the API refuses those. Every
        // call that does not say otherwise is made the way a browser makes it, on the workspace's own address.
        if (slug is not null) request.Headers.Host = $"{slug}.runasp.net";
        else if (tenantHeader is null) request.Headers.Host = $"{ApiFactory.AlphaSlug}.runasp.net";
        if (tenantHeader is not null) request.Headers.Add("X-Tenant", tenantHeader);
        // A browser on a workspace's site names that workspace twice: it is on the address, and the front sends the
        // header on every call. A write needs the header, because the address alone may not choose a workspace for
        // one, so the harness sends both the way the browser does. A test that wants the address and nothing else -
        // which is the whole point of the rule - passes addressOnly.
        // Only an anonymous write needs it: a token already names the workspace, and a header naming a different
        // one is refused by the binding, so adding it to a signed-in call would break the call rather than model it.
        else if (!addressOnly && token is null && IsWrite(method))
        {
            request.Headers.Add("X-Tenant", slug ?? ApiFactory.AlphaSlug);
        }
        if (body is not null) request.Content = JsonContent.Create(body);
        return await _client.SendAsync(request);
    }

    private static bool IsWrite(HttpMethod method) =>
        method == HttpMethod.Post || method == HttpMethod.Put || method == HttpMethod.Patch || method == HttpMethod.Delete;

    public Task<HttpResponseMessage> GetAsync(string path, string? token = null, string? slug = null,
        string? tenantHeader = null, bool addressOnly = false) => SendAsync(HttpMethod.Get, path, null, token, slug, tenantHeader, addressOnly);

    public Task<HttpResponseMessage> PostAsync(string path, object? body = null, string? token = null,
        string? slug = null, string? tenantHeader = null, bool addressOnly = false) => SendAsync(HttpMethod.Post, path, body, token, slug, tenantHeader, addressOnly);

    public Task<HttpResponseMessage> PutAsync(string path, object? body = null, string? token = null,
        string? slug = null) => SendAsync(HttpMethod.Put, path, body, token, slug);

    public Task<HttpResponseMessage> PatchAsync(string path, object? body = null, string? token = null,
        string? slug = null, bool addressOnly = false) => SendAsync(HttpMethod.Patch, path, body, token, slug, null, addressOnly);

    public Task<HttpResponseMessage> DeleteAsync(string path, string? token = null, string? slug = null) =>
        SendAsync(HttpMethod.Delete, path, null, token, slug);

    /// <summary>
    /// A POST that also carries one named header, which is how a provider's callback is gated. It is made on a
    /// workspace's address like every other call here: a request that names no workspace is refused before any
    /// endpoint sees it, which would read as "the callback is off" rather than "the harness forgot the address".
    /// </summary>
    public async Task<HttpResponseMessage> PostWithHeaderAsync(string path, object? body, string name, string value,
        string? slug = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.Host = $"{slug ?? ApiFactory.AlphaSlug}.runasp.net";
        // A provider's callback is an anonymous write too, and it arrives at the workspace's own address with the
        // header the front sends: without one the request names no workspace and the API refuses it before the key
        // is ever checked, which would read as "the callback is off" rather than "the key was wrong".
        request.Headers.Add("X-Tenant", slug ?? ApiFactory.AlphaSlug);
        request.Headers.Add(name, value);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await _client.SendAsync(request);
    }

    public void Dispose()
    {
        // Best effort and synchronous: a failed cleanup must not fail a test that already passed, and the next
        // test's own assertions are what report a leftover team.
        foreach (var (id, token, slug) in _teams)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/admin/teams/{id}");
                request.Headers.Host = $"{slug}.runasp.net";
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                // The test server answers asynchronously only, so the synchronous Send is not available here.
                _client.SendAsync(request).GetAwaiter().GetResult().Dispose();
            }
            catch (Exception)
            {
                // the workspace is torn down with the suite anyway
            }
        }

        _client.Dispose();
    }
}

public static class Json
{
    public static async Task<JsonElement> BodyAsync(this HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        return string.IsNullOrWhiteSpace(text) ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    public static async Task<string> TextAsync(this HttpResponseMessage response) => await response.Content.ReadAsStringAsync();

    /// <summary>The id of the first row of a paged or plain list, whichever shape the endpoint answers with.</summary>
    public static Guid FirstId(this JsonElement body)
    {
        if (body.ValueKind == JsonValueKind.Array) return body[0].GetProperty("id").GetGuid();
        if (body.TryGetProperty("items", out var items)) return items[0].GetProperty("id").GetGuid();
        return body.GetProperty("id").GetGuid();
    }
}
