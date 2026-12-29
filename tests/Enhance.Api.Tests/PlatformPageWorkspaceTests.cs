using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The console's platform page belongs to the platform, not to whoever is signed in.
///
/// The two are the same workspace only while the console is used from inside the platform's own workspace. A console
/// component can be granted to somebody outside it, and then the difference matters: without an explicit binding the
/// Front page screen opens on the guest's own page, and a save writes blocks and translations into that workspace
/// while the platform's real page stays as it was. Nothing errors, nothing looks wrong, and the page nobody edited is
/// the one the site serves.
///
/// So this is proved from the outside, as the guest: the screen opens on the platform's page, a save lands on the
/// platform's page, the platform's public page carries the change, and the guest's own workspace gains nothing.
/// </summary>
public sealed class PlatformPageWorkspaceTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _api;

    public PlatformPageWorkspaceTests(ApiFactory api) => _api = api;

    // No apostrophe in the marker: the API escapes one as \u0027 inside the JSON, so a substring search for it would
    // fail on a page that carries it correctly.
    private const string PageMarker = "Edited from another workspace, on the platform page.";
    private const string SlideTitle = "A slide the guest wrote.";

    private const string GuestEmail = "guest@beta.local";

    /// <summary>
    /// The guest: a Manager in another workspace who has been granted the console's page component. A Manager and not
    /// that workspace's Admin, because the resolver gives an Admin their own workspace's components and the platform's
    /// defaults, and a grant row cannot reach them: the console is not something a workspace admin can hold. The grant
    /// row is written directly because it belongs to the guest's workspace, and this is the row the console writes when
    /// it grants the component from inside it.
    /// </summary>
    private async Task<string> GuestWithTheConsolePageAsync(HttpClient client)
    {
        using (var request = new HttpRequestMessage(HttpMethod.Post, "/api/admin/users"))
        {
            request.Headers.Add("X-Tenant", ApiFactory.BetaSlug);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _api.BetaAdminToken);
            request.Content = JsonContent.Create(new
            {
                email = GuestEmail,
                fullName = "Guest Person",
                password = ApiFactory.MemberPassword,
                role = "Manager"
            });
            (await client.SendAsync(request)).EnsureSuccessStatusCode();
        }

        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var guestId = await db.Users.IgnoreQueryFilters()
                .Where(u => u.Email == GuestEmail).Select(u => u.Id).SingleAsync();

            db.ComponentPermissions.Add(new ComponentPermission
            {
                TenantId = _api.BetaTenantId,
                ComponentKey = "platform.content",
                UserId = guestId,
                IsVisible = true
            });
            await db.SaveChangesAsync();
        }

        return await ApiFactory.TokenAsync(client, GuestEmail, ApiFactory.MemberPassword);
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path,
        string? token, string slug, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add("X-Tenant", slug);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await client.SendAsync(request);
    }

    /// <summary>The page as the console reads it, shaped the way the write takes it, so a test changes one thing.</summary>
    private static List<Dictionary<string, object?>> Sections(JsonElement page)
    {
        var sections = new List<Dictionary<string, object?>>();
        foreach (var section in page.GetProperty("sections").EnumerateArray())
        {
            var items = new List<Dictionary<string, object?>>();
            foreach (var item in section.GetProperty("items").EnumerateArray())
            {
                items.Add(new Dictionary<string, object?>
                {
                    ["id"] = item.GetProperty("id").GetString(),
                    ["media"] = Media(item),
                    ["translations"] = Texts(item)
                });
            }

            sections.Add(new Dictionary<string, object?>
            {
                ["id"] = section.GetProperty("id").GetString(),
                ["key"] = section.GetProperty("key").GetString(),
                ["kind"] = section.GetProperty("kind").GetString(),
                ["isVisible"] = section.GetProperty("isVisible").GetBoolean(),
                ["media"] = Media(section),
                ["translations"] = Texts(section),
                ["items"] = items
            });
        }

        return sections;
    }

    /// <summary>A string on a JSON object, or null: the API drops nulls, so an absent key is a null here.</summary>
    private static string? Str(JsonElement owner, string name) =>
        owner.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static Dictionary<string, object?> Media(JsonElement owner)
    {
        var media = owner.TryGetProperty("media", out var element) ? element : default;
        return new Dictionary<string, object?>
        {
            ["type"] = media.ValueKind == JsonValueKind.Object ? Str(media, "type") : null,
            ["url"] = media.ValueKind == JsonValueKind.Object ? Str(media, "url") : null,
            ["posterUrl"] = media.ValueKind == JsonValueKind.Object ? Str(media, "posterUrl") : null
        };
    }

    private static Dictionary<string, object?> Texts(JsonElement owner)
    {
        var result = new Dictionary<string, object?>();
        foreach (var language in owner.GetProperty("translations").EnumerateObject())
        {
            var fields = new Dictionary<string, object?>();
            foreach (var field in language.Value.EnumerateObject())
                fields[field.Name] = field.Value.ValueKind == JsonValueKind.Null ? null : field.Value.GetString();
            result[language.Name] = fields;
        }

        return result;
    }

    private static Dictionary<string, object?> Fields(Dictionary<string, object?> owner, string language) =>
        (Dictionary<string, object?>)((Dictionary<string, object?>)owner["translations"]!)[language]!;

    [Fact]
    public async Task A_console_guest_in_another_workspace_edits_the_platform_page_and_not_their_own()
    {
        using var client = _api.Client();
        var guestToken = await GuestWithTheConsolePageAsync(client);

        // The screen opens on the platform's page. Without the binding it opens on nothing: the guest's workspace has
        // no 'platform' page at all, and this read answers 409 with a sentence about the workspace being unbuilt.
        var read = await SendAsync(client, HttpMethod.Get, "/api/platform/page",
            guestToken, ApiFactory.BetaSlug);
        Assert.True(read.StatusCode == HttpStatusCode.OK, await read.Content.ReadAsStringAsync());

        using var document = JsonDocument.Parse(await read.Content.ReadAsStringAsync());
        var sections = Sections(document.RootElement);
        Assert.Contains(sections, s => (string?)s["key"] == "hero");

        // One edit to a block's words, and one slide under it.
        var hero = sections.Single(s => (string?)s["key"] == "hero");
        Fields(hero, "en")["title"] = PageMarker;
        hero["items"] = new List<Dictionary<string, object?>>
        {
            new()
            {
                ["url"] = "/signup",
                ["media"] = new Dictionary<string, object?> { ["type"] = "image", ["url"] = "/assets/images/hero-1.jpg", ["posterUrl"] = null },
                ["translations"] = new Dictionary<string, object?>
                {
                    ["en"] = new Dictionary<string, object?> { ["title"] = SlideTitle }
                }
            }
        };

        var save = await SendAsync(client, HttpMethod.Put, "/api/platform/page",
            guestToken, ApiFactory.BetaSlug, new { sections });
        Assert.True(save.IsSuccessStatusCode, await save.Content.ReadAsStringAsync());

        // The platform's own page carries both, as anyone visiting the platform sees it.
        var publicPage = await SendAsync(client, HttpMethod.Get, "/api/content/platform/page", null, ApiFactory.AlphaSlug);
        var published = await publicPage.Content.ReadAsStringAsync();
        Assert.Contains(PageMarker, published);

        var slider = await SendAsync(client, HttpMethod.Get, "/api/content/platform/hero",
            guestToken, ApiFactory.BetaSlug);
        var slides = await slider.Content.ReadAsStringAsync();
        Assert.Contains(SlideTitle, slides);

        // And nothing at all was written into the guest's own workspace.
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.False(await db.SitePages.IgnoreQueryFilters()
                .AnyAsync(p => p.TenantId == _api.BetaTenantId && p.Slug == "platform"));
            Assert.False(await db.Translations.IgnoreQueryFilters()
                .AnyAsync(t => t.TenantId == _api.BetaTenantId && t.Value == PageMarker));
        }
    }
}
