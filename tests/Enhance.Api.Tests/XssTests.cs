using System.Net;
using System.Text.Json;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Payloads that a browser would execute if it ever received them as markup. The API's half of the job is to keep
/// them as text: the same string comes back through JSON, with a JSON content type, with nosniff, and never as raw
/// markup in the body. The other half is the front end: it must render these values through interpolation and must
/// never put them in innerHTML or bypass Angular's sanitizer.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class XssTests
{
    private readonly ApiFactory _factory;

    public XssTests(ApiFactory factory) => _factory = factory;

    private static readonly string[] Payloads =
    [
        "<img src=x onerror=alert(1)>",
        "\"><script>alert('x')</script>",
        "<svg/onload=alert(1)>",
        "javascript:alert(1)"
    ];

    private static async Task AssertJsonAndSafeAsync(HttpResponseMessage response)
    {
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        var raw = await response.TextAsync();
        Assert.DoesNotContain("<img", raw);
        Assert.DoesNotContain("<script", raw);
        Assert.DoesNotContain("<svg", raw);
    }

    [Theory]
    [MemberData(nameof(PayloadSet))]
    public async Task A_property_title_and_description_round_trips_as_text(string payload)
    {
        using var api = new Api(_factory);
        var created = await api.PostAsync("/api/admin/properties", new
        {
            title = payload, description = payload, price = 500_000m, bedrooms = 1, bathrooms = 1, areaSqm = 80.0,
            city = "Cairo", district = payload, isPublished = true, isFeatured = false
        }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.BodyAsync()).GetProperty("id").GetGuid();

        var read = await api.GetAsync($"/api/admin/properties/{id}", _factory.OperatorToken, ApiFactory.AlphaSlug);
        await AssertJsonAndSafeAsync(read);
        var body = await read.BodyAsync();
        Assert.Equal(payload, body.GetProperty("title").GetString());
        Assert.Equal(payload, body.GetProperty("description").GetString());
        Assert.Equal(payload, body.GetProperty("district").GetString());
    }

    [Theory]
    [MemberData(nameof(PayloadSet))]
    public async Task A_visitors_name_and_message_stored_from_the_public_site_round_trips_as_text(string payload)
    {
        using var api = new Api(_factory);
        var submitted = await api.PostAsync("/api/leads", new
        {
            name = payload, email = $"xss-{Guid.NewGuid():N}@example.com", message = payload, phone = "+201000000000"
        }, slug: ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.Created, submitted.StatusCode);
        var id = (await submitted.BodyAsync()).GetProperty("id").GetGuid();

        var list = await api.GetAsync("/api/admin/leads?pageSize=100", _factory.OperatorToken, ApiFactory.AlphaSlug);
        await AssertJsonAndSafeAsync(list);
        var row = (await list.BodyAsync()).GetProperty("items").EnumerateArray().First(l => l.GetProperty("id").GetGuid() == id);
        Assert.Equal(payload, row.GetProperty("name").GetString());
        Assert.Equal(payload, row.GetProperty("message").GetString());
    }

    [Theory]
    [MemberData(nameof(PayloadSet))]
    public async Task A_persons_name_round_trips_as_text(string payload)
    {
        using var api = new Api(_factory);
        var email = $"xss-person-{Guid.NewGuid():N}@alpha.local";
        var created = await api.PostAsync("/api/admin/users",
            new { email, fullName = payload, password = ApiFactory.MemberPassword, role = "Sales" }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var list = await api.GetAsync("/api/admin/users?pageSize=100", _factory.OperatorToken, ApiFactory.AlphaSlug);
        await AssertJsonAndSafeAsync(list);
        Assert.Contains((await list.BodyAsync()).GetProperty("items").EnumerateArray(),
            u => u.GetProperty("fullName").GetString() == payload);
    }

    [Theory]
    [MemberData(nameof(PayloadSet))]
    public async Task Project_text_round_trips_as_text(string payload)
    {
        using var api = new Api(_factory);
        var created = await api.PostAsync("/api/admin/projects", new
        {
            name = payload, description = payload, city = "Cairo", district = "New Cairo", isPublished = true
        }, _factory.OperatorToken);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var slug = (await created.BodyAsync()).GetProperty("slug").GetString();

        var read = await api.GetAsync($"/api/projects/{slug}", slug: ApiFactory.AlphaSlug);
        await AssertJsonAndSafeAsync(read);
        var body = await read.BodyAsync();
        Assert.Equal(payload, body.GetProperty("name").GetString());
        Assert.Equal(payload, body.GetProperty("description").GetString());
    }

    [Theory]
    [MemberData(nameof(PayloadSet))]
    public async Task Site_text_and_the_workspace_name_round_trip_as_text(string payload)
    {
        using var api = new Api(_factory);
        var brand = (await (await api.GetAsync("/api/content/site", slug: ApiFactory.AlphaSlug)).BodyAsync())
            .GetProperty("settings").GetProperty("brand.name").GetString();
        try
        {
            var update = await api.PutAsync("/api/admin/content/settings", new
            {
                settings = new[] { new { key = "brand.name", value = payload, group = "brand" } }
            }, _factory.OperatorToken);
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);

            var site = await api.GetAsync("/api/content/site", slug: ApiFactory.AlphaSlug);
            await AssertJsonAndSafeAsync(site);
            Assert.Equal(payload, (await site.BodyAsync()).GetProperty("settings").GetProperty("brand.name").GetString());
        }
        finally
        {
            await api.PutAsync("/api/admin/content/settings", new
            {
                settings = new[] { new { key = "brand.name", value = brand, group = "brand" } }
            }, _factory.OperatorToken);
        }
    }

    [Theory]
    [MemberData(nameof(PayloadSet))]
    public async Task A_payload_in_search_and_filters_comes_back_escaped_or_not_at_all(string payload)
    {
        using var api = new Api(_factory);
        var paths = new[]
        {
            $"/api/properties/?q={Uri.EscapeDataString(payload)}",
            $"/api/properties/?city={Uri.EscapeDataString(payload)}",
            $"/api/properties/?sort={Uri.EscapeDataString(payload)}",
            $"/api/projects/?q={Uri.EscapeDataString(payload)}",
            $"/api/admin/leads?status={Uri.EscapeDataString(payload)}"
        };
        foreach (var path in paths)
        {
            var response = await api.GetAsync(path, path.StartsWith("/api/admin") ? _factory.OperatorToken : null, ApiFactory.AlphaSlug);
            Assert.NotEqual(HttpStatusCode.InternalServerError, response.StatusCode);
            if (response.StatusCode != HttpStatusCode.OK) continue;
            var raw = await response.TextAsync();
            Assert.DoesNotContain("<img", raw);
            Assert.DoesNotContain("<script", raw);
            Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
            JsonDocument.Parse(raw).Dispose();
        }
    }

    [Fact]
    public async Task The_api_escapes_markup_in_json_so_a_stray_render_cannot_execute_it()
    {
        using var api = new Api(_factory);
        var created = await api.PostAsync("/api/admin/properties", new
        {
            title = "<img src=x onerror=alert(1)>", price = 100_000m, bedrooms = 1, bathrooms = 1, areaSqm = 50.0,
            city = "Cairo", district = "Giza", isPublished = true, isFeatured = false
        }, _factory.OperatorToken);
        var id = (await created.BodyAsync()).GetProperty("id").GetGuid();
        var raw = await (await api.GetAsync($"/api/admin/properties/{id}", _factory.OperatorToken, ApiFactory.AlphaSlug)).TextAsync();
        Assert.Contains("\\u003C", raw);
    }

    public static TheoryData<string> PayloadSet()
    {
        var data = new TheoryData<string>();
        foreach (var payload in Payloads) data.Add(payload);
        return data;
    }
}
