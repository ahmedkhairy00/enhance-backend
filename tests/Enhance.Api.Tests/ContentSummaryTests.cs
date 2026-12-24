using System.Net;
using System.Text.Json;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The site's frame, without its pages.
///
/// <para>The landing page used to download every published page document to render one of them: three complete pages
/// in one response, two of them thrown away. The summary answers with the language, the menu, the settings and the
/// interface overrides, and each page fetches its own document. These hold both halves of that: the summary carries
/// the whole frame and no page, and the whole-site route keeps the shape anything else still reads.</para>
///
/// <para>The interface overrides are checked on purpose. They are the one part of the payload that looks like it
/// belongs to a page and does not: every screen reads them, so a summary without them would quietly un-translate a
/// workspace that had rewritten its own labels.</para>
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ContentSummaryTests
{
    private readonly ApiFactory _factory;

    public ContentSummaryTests(ApiFactory factory) => _factory = factory;

    private static readonly string[] Frame = { "language", "isRtl", "defaultLanguage", "languages", "settings", "navigation", "strings", "hasPages" };

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await response.TextAsync());
        return await response.BodyAsync();
    }

    [Fact]
    public async Task The_summary_carries_the_frame_and_no_page()
    {
        using var api = new Api(_factory);
        var body = await JsonAsync(await api.GetAsync("/api/content/site/summary?lang=ar", slug: ApiFactory.AlphaSlug));

        foreach (var key in Frame)
            Assert.True(body.TryGetProperty(key, out _), $"The summary is missing '{key}'.");
        Assert.False(body.TryGetProperty("pages", out _), "The summary still carries the page documents it exists to avoid.");
        Assert.Equal("ar", body.GetProperty("language").GetString());
        Assert.True(body.GetProperty("isRtl").GetBoolean());
        Assert.NotEmpty(body.GetProperty("languages").EnumerateArray());
        // The menu needs to know whether the workspace has pages of its own, and the summary is now the only thing
        // it reads, so the answer travels with the frame.
        Assert.True(body.GetProperty("hasPages").GetBoolean(), "The fixture workspace has published pages.");
    }

    [Fact]
    public async Task The_summary_and_the_whole_site_agree_about_the_frame()
    {
        using var api = new Api(_factory);
        var summary = await JsonAsync(await api.GetAsync("/api/content/site/summary?lang=ar", slug: ApiFactory.AlphaSlug));
        var whole = await JsonAsync(await api.GetAsync("/api/content/site?lang=ar", slug: ApiFactory.AlphaSlug));

        // The old route is untouched: it still carries its pages.
        Assert.True(whole.TryGetProperty("pages", out var pages), "The whole-site route lost its pages.");
        Assert.True(pages.GetArrayLength() > 0, "The fixture workspace has no published page to compare with.");

        foreach (var key in new[] { "language", "isRtl", "defaultLanguage", "languages", "settings", "navigation" })
            Assert.Equal(whole.GetProperty(key).GetRawText(), summary.GetProperty(key).GetRawText());
    }

    [Fact]
    public async Task An_interface_override_reaches_the_summary()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var tenantId = db.Properties.Select(p => p.TenantId).First();
        var value = $"ملف تجريبي {Guid.NewGuid():N}";
        db.Translations.Add(new Translation
        {
            TenantId = tenantId, LanguageCode = "ar", Namespace = "ui", EntityKey = "nav.home", Field = "label", Value = value
        });
        await db.SaveChangesAsync();

        using var api = new Api(_factory);
        var summary = await JsonAsync(await api.GetAsync("/api/content/site/summary?lang=ar", slug: ApiFactory.AlphaSlug));
        Assert.Equal(value, summary.GetProperty("strings").GetProperty("nav.home").GetString());
    }

    [Fact]
    public async Task A_repeat_visit_is_answered_with_a_304_and_the_bytes_carry_an_etag()
    {
        using var api = new Api(_factory);
        var first = await api.GetAsync("/api/content/site/summary?lang=ar", slug: ApiFactory.AlphaSlug);
        var body = await JsonAsync(first);

        Assert.NotNull(first.Headers.ETag);
        Assert.Equal(body.GetRawText().Length > 0, true);
        var cacheControl = first.Headers.CacheControl;
        Assert.NotNull(cacheControl);
        Assert.True(cacheControl!.Public, "A content answer a browser may keep has to say so.");
        Assert.True(cacheControl.MaxAge is { TotalSeconds: > 0 }, "The content answer carries no lifetime.");

        var repeat = new HttpRequestMessage(HttpMethod.Get, "/api/content/site/summary?lang=ar");
        repeat.Headers.Host = $"{ApiFactory.AlphaSlug}.runasp.net";
        repeat.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        using var client = _factory.CreateClient();
        var second = await client.SendAsync(repeat);

        Assert.Equal(HttpStatusCode.NotModified, second.StatusCode);
        Assert.Empty(await second.Content.ReadAsStringAsync());
    }
}
