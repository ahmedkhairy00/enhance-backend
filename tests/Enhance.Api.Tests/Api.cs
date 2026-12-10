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

    public Api(ApiFactory factory) => _client = factory.Client();

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null,
        string? token = null, string? slug = null, string? tenantHeader = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        // A request that names neither an address nor a header names no workspace, and the API refuses those. Every
        // call that does not say otherwise is made the way a browser makes it, on the workspace's own address.
        if (slug is not null) request.Headers.Host = $"{slug}.runasp.net";
        else if (tenantHeader is null) request.Headers.Host = $"{ApiFactory.AlphaSlug}.runasp.net";
        if (tenantHeader is not null) request.Headers.Add("X-Tenant", tenantHeader);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await _client.SendAsync(request);
    }

    public Task<HttpResponseMessage> GetAsync(string path, string? token = null, string? slug = null,
        string? tenantHeader = null) => SendAsync(HttpMethod.Get, path, null, token, slug, tenantHeader);

    public Task<HttpResponseMessage> PostAsync(string path, object? body = null, string? token = null,
        string? slug = null, string? tenantHeader = null) => SendAsync(HttpMethod.Post, path, body, token, slug, tenantHeader);

    public Task<HttpResponseMessage> PutAsync(string path, object? body = null, string? token = null,
        string? slug = null) => SendAsync(HttpMethod.Put, path, body, token, slug);

    public Task<HttpResponseMessage> PatchAsync(string path, object? body = null, string? token = null,
        string? slug = null) => SendAsync(HttpMethod.Patch, path, body, token, slug);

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
        request.Headers.Add(name, value);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await _client.SendAsync(request);
    }

    public void Dispose() => _client.Dispose();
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
