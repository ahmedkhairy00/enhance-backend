using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The company's own profile and its logo.
///
/// The promise these hold is the one that matters on a public route: a visitor learns the company's name and sees its
/// mark, and learns nothing else about it. The field list of the public projection is pinned, so adding a field there
/// is a deliberate act rather than a side effect.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class TenantProfileTests
{
    private readonly ApiFactory _factory;

    public TenantProfileTests(ApiFactory factory) => _factory = factory;

    /// <summary>A real 1x1 PNG. The validator checks the bytes, so a made-up array would be refused before it got anywhere.</summary>
    private const string OnePixelPng =
        "iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAAbElEQVR4nA3JQQEAMAgDMZSgpEqqhOepQAlKqmjLN1VFFypcTLHFFSmqmm7UuJlmm2vSP0QLCYsRK05EP0wbGZsxa87EP4YeNHiYYYcbMj+WXrR4mWWXW7I/jj50+JhjjztyP0IHBYcJGy4kPLAsVIExyOP/AAAAAElFTkSuQmCC";

    private async Task<HttpResponseMessage> UploadLogoAsync(string token, byte[] bytes, string contentType)
    {
        using var client = _factory.Client();
        using var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        content.Add(file, "file", "logo.png");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/tenant/profile/logo") { Content = content };
        request.Headers.Host = $"{ApiFactory.AlphaSlug}.runasp.net";
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    [Fact]
    public async Task The_public_profile_carries_the_name_the_slug_and_the_logo_and_nothing_else()
    {
        using var api = new Api(_factory);

        var response = await api.GetAsync("/api/public/tenant");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var raw = await response.TextAsync();
        var body = await response.BodyAsync();

        // The API drops nulls, so a workspace with no logo answers with two fields, never a broken one. What is pinned
        // is the closed set: nothing outside these three can appear, whatever the workspace has set.
        // The closed set: the company's own published details and nothing else. A workspace with nothing filled answers
        // with two fields, because the API drops nulls, and every field here is optional.
        var allowed = new[] { "name", "slug", "logoUrl", "phone", "email", "address" };
        var fields = body.EnumerateObject().Select(p => p.Name).ToList();
        Assert.All(fields, f => Assert.Contains(f, allowed));
        Assert.Contains("name", fields);
        Assert.Contains("slug", fields);

        // Nothing about the company's standing, its people or what it pays may be readable by a stranger.
        foreach (var forbidden in new[] { "licence", "license", "plan", "isActive", "primaryDomain", "createdAt", "id" })
            Assert.DoesNotContain(forbidden, raw, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task An_admin_sets_a_logo_and_both_reads_show_it()
    {
        using var api = new Api(_factory);

        var uploaded = await UploadLogoAsync(_factory.AlphaAdminToken, Convert.FromBase64String(OnePixelPng), "image/png");
        Assert.True(uploaded.IsSuccessStatusCode, await uploaded.TextAsync());
        var logoUrl = (await uploaded.BodyAsync()).GetProperty("logoUrl").GetString();
        Assert.False(string.IsNullOrWhiteSpace(logoUrl));

        var admin = await api.GetAsync("/api/tenant/profile", _factory.AlphaAdminToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, admin.StatusCode);
        Assert.Equal(logoUrl, (await admin.BodyAsync()).GetProperty("logoUrl").GetString());

        // The public page reads the same value from its own projection.
        var publicProfile = await api.GetAsync("/api/public/tenant");
        Assert.Equal(logoUrl, (await publicProfile.BodyAsync()).GetProperty("logoUrl").GetString());

        var cleared = await api.DeleteAsync("/api/tenant/profile/logo", _factory.AlphaAdminToken, ApiFactory.AlphaSlug);
        Assert.True(cleared.IsSuccessStatusCode, await cleared.TextAsync());

        // The API drops nulls, so a cleared logo is an absent key rather than a null one: the page falls back to the
        // platform mark either way, and a client that reads a missing key as "no logo" is right.
        var after = await api.GetAsync("/api/public/tenant");
        Assert.False((await after.BodyAsync()).TryGetProperty("logoUrl", out var clearedValue));
        Assert.True(clearedValue.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null);
    }

    [Fact]
    public async Task An_admin_publishes_the_company_s_own_details_and_the_public_page_shows_them()
    {
        using var api = new Api(_factory);

        var saved = await api.PutAsync("/api/tenant/profile", new
        {
            phone = "+20 2 2735 0000",
            email = "desk@alpha.local",
            address = "12 Nile Street, Giza"
        }, _factory.AlphaAdminToken, ApiFactory.AlphaSlug);
        Assert.True(saved.IsSuccessStatusCode, await saved.TextAsync());

        var publicProfile = await api.GetAsync("/api/public/tenant");
        var body = await publicProfile.BodyAsync();
        Assert.Equal("+20 2 2735 0000", body.GetProperty("phone").GetString());
        Assert.Equal("desk@alpha.local", body.GetProperty("email").GetString());
        Assert.Equal("12 Nile Street, Giza", body.GetProperty("address").GetString());

        // Clearing a field removes the row from the page rather than printing a blank one.
        var cleared = await api.PutAsync("/api/tenant/profile", new { phone = "", email = "desk@alpha.local", address = (string?)null },
            _factory.AlphaAdminToken, ApiFactory.AlphaSlug);
        Assert.True(cleared.IsSuccessStatusCode, await cleared.TextAsync());

        var after = await (await api.GetAsync("/api/public/tenant")).BodyAsync();
        Assert.False(after.TryGetProperty("phone", out _));
        Assert.Equal("desk@alpha.local", after.GetProperty("email").GetString());
    }

    [Fact]
    public async Task A_contact_email_that_is_not_an_address_is_refused()
    {
        using var api = new Api(_factory);

        var refused = await api.PutAsync("/api/tenant/profile", new { phone = "+201000000000", email = "not-an-address" },
            _factory.AlphaAdminToken, ApiFactory.AlphaSlug);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("address", (await refused.BodyAsync()).GetProperty("detail").GetString()!);
    }

    [Fact]
    public async Task A_manager_cannot_change_the_workspace_logo()
    {
        var refused = await UploadLogoAsync(_factory.ManagerToken, Convert.FromBase64String(OnePixelPng), "image/png");

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }

    [Fact]
    public async Task A_file_that_is_not_an_image_is_refused()
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes("this is not a picture");

        var refused = await UploadLogoAsync(_factory.AlphaAdminToken, bytes, "image/png");

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("image", (await refused.BodyAsync()).GetProperty("detail").GetString()!,
            StringComparison.OrdinalIgnoreCase);
    }
}

