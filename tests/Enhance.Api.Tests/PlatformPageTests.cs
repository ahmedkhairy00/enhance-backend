using System.Net;
using System.Text.Json;
using Enhance.Api.Data;
using Enhance.Api.Features.Tenancy;
using Enhance.Api.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The platform's own page, whole. One write owns every block on it, including the slider, so the console and the page
/// cannot disagree about what is on it. The page reads without a token; nobody but the operator writes it; and a bad
/// field is refused as a whole request rather than half applied.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class PlatformPageTests
{
    private readonly ApiFactory _factory;

    public PlatformPageTests(ApiFactory factory) => _factory = factory;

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

    /// <summary>The page as the console reads it, shaped the way the write takes it, so a test changes one thing.</summary>
    private async Task<List<Dictionary<string, object?>>> SectionsAsync(Api api)
    {
        var response = await api.GetAsync("/api/platform/page", _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.True(response.IsSuccessStatusCode, await response.TextAsync());
        var page = await response.BodyAsync();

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

    private static Dictionary<string, object?> Section(List<Dictionary<string, object?>> sections, string key) =>
        sections.Single(s => string.Equals((string?)s["key"], key, StringComparison.Ordinal));

    private static Dictionary<string, object?> Fields(Dictionary<string, object?> owner, string language) =>
        (Dictionary<string, object?>)((Dictionary<string, object?>)((Dictionary<string, object?>)owner["translations"]!)[language]!)!;

    private Task<HttpResponseMessage> SaveAsync(Api api, List<Dictionary<string, object?>> sections) =>
        api.PutAsync("/api/platform/page", new { sections }, _factory.OperatorToken, ApiFactory.AlphaSlug);

    private static async Task<JsonElement> PublicAsync(Api api, string? lang = null) =>
        await (await api.GetAsync("/api/content/platform/page" + (lang is null ? "" : $"?lang={lang}"), null,
            ApiFactory.AlphaSlug)).BodyAsync();

    [Fact]
    public async Task The_operator_writes_a_block_and_the_page_reads_it_back_in_order()
    {
        using var api = new Api(_factory);
        var sections = await SectionsAsync(api);
        Assert.True(sections.Count >= 6, "the seeded page carries its blocks");

        // The hero's own words, in the page's language and in Arabic, and one slide under them.
        var hero = Section(sections, "hero");
        Fields(hero, "en")["title"] = "The place your brokerage works from.";
        Fields(hero, "ar")["title"] = "المكان الذي يعمل منه مكتبك";
        hero["items"] = new List<Dictionary<string, object?>>
        {
            new()
            {
                ["url"] = "/signup",
                ["media"] = new Dictionary<string, object?> { ["type"] = "image", ["url"] = "/assets/images/hero-1.jpg", ["posterUrl"] = null },
                ["translations"] = new Dictionary<string, object?>
                {
                    ["en"] = new Dictionary<string, object?> { ["title"] = "One desk", ["body"] = "Every listing in one place." },
                    ["ar"] = new Dictionary<string, object?> { ["title"] = "مكتب واحد" }
                }
            }
        };

        // A block turned off, and one block moved to the front: the write takes the order it is sent in.
        Section(sections, "gate-nots")["isVisible"] = false;
        var moved = Section(sections, "close");
        sections.Remove(moved);
        sections.Insert(0, moved);

        var save = await SaveAsync(api, sections);
        Assert.True(save.IsSuccessStatusCode, await save.TextAsync());

        // The page: the block that is off is not there, and the first block is the one that was moved there.
        var page = await PublicAsync(api);
        var rendered = page.GetProperty("sections").EnumerateArray().ToList();
        Assert.DoesNotContain(rendered, s => s.GetProperty("key").GetString() == "gate-nots");
        Assert.Equal("close", rendered[0].GetProperty("key").GetString());

        var renderedHero = rendered.Single(s => s.GetProperty("key").GetString() == "hero");
        Assert.Equal("The place your brokerage works from.", renderedHero.GetProperty("text").GetProperty("title").GetString());
        var slide = renderedHero.GetProperty("items").EnumerateArray().Single();
        Assert.Equal("image", slide.GetProperty("media").GetProperty("type").GetString());
        Assert.Equal("/assets/images/hero-1.jpg", slide.GetProperty("media").GetProperty("url").GetString());
        Assert.Equal("One desk", slide.GetProperty("text").GetProperty("title").GetString());
        // The slide's one way in travels with the item, not with a language.
        Assert.Equal("/signup", slide.GetProperty("url").GetString());

        // The same page in Arabic: the translated words, and the slide's Arabic headline.
        var arabic = await PublicAsync(api, "ar");
        var arabicHero = arabic.GetProperty("sections").EnumerateArray()
            .Single(s => s.GetProperty("key").GetString() == "hero");
        Assert.Equal("المكان الذي يعمل منه مكتبك", arabicHero.GetProperty("text").GetProperty("title").GetString());
        Assert.Equal("مكتب واحد",
            arabicHero.GetProperty("items").EnumerateArray().Single().GetProperty("text").GetProperty("title").GetString());

        // The console's read carries every language nested on the block and on the item, as the write took them.
        var console = await (await api.GetAsync("/api/platform/page", _factory.OperatorToken, ApiFactory.AlphaSlug)).BodyAsync();
        var consoleHero = console.GetProperty("sections").EnumerateArray()
            .Single(s => s.GetProperty("key").GetString() == "hero");
        Assert.Equal("المكان الذي يعمل منه مكتبك",
            consoleHero.GetProperty("translations").GetProperty("ar").GetProperty("title").GetString());
        var consoleItem = consoleHero.GetProperty("items").EnumerateArray().Single();
        Assert.Equal("مكتب واحد",
            consoleItem.GetProperty("translations").GetProperty("ar").GetProperty("title").GetString());
        Assert.True(console.TryGetProperty("updatedAt", out _));
    }

    [Fact]
    public async Task The_page_ships_nine_blocks_and_the_two_with_nothing_to_show_start_hidden()
    {
        using var api = new Api(_factory);
        var page = await (await api.GetAsync("/api/platform/page", _factory.OperatorToken, ApiFactory.AlphaSlug)).BodyAsync();
        var sections = page.GetProperty("sections").EnumerateArray().ToList();
        var keys = sections.Select(s => s.GetProperty("key").GetString()).ToList();

        Assert.Equal(new[] { "hero", "holds", "who", "day", "evidence", "gate-gets", "gate-nots", "price", "close" },
            keys.OrderBy(k => Array.IndexOf(new[] { "hero", "holds", "who", "day", "evidence", "gate-gets", "gate-nots", "price", "close" }, k)).ToList());
        Assert.Contains("price", keys);

        // The desk screenshot and the price have nothing true to show yet, so they are off until somebody fills them.
        Assert.False(sections.Single(s => s.GetProperty("key").GetString() == "price").GetProperty("isVisible").GetBoolean());
        Assert.False(sections.Single(s => s.GetProperty("key").GetString() == "evidence").GetProperty("isVisible").GetBoolean());
    }

    [Fact]
    public async Task A_page_seeded_before_a_block_existed_gets_that_block_added_off_and_empty()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var tenant = scope.ServiceProvider.GetRequiredService<ITenantContext>();
        var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("platform-page-test");

        // The page as an older database has it: no price block at all.
        var page = await db.SitePages.Include(p => p.Sections).FirstAsync(p => p.Slug == "platform");
        var price = page.Sections.SingleOrDefault(s => s.Key == "price");
        if (price is not null)
        {
            db.SiteSections.Remove(price);
            await db.SaveChangesAsync();
        }

        var before = page.Sections.Where(s => s.Key != "price").OrderBy(s => s.SortOrder)
            .Select(s => (s.Key, s.Title, s.IsPublished)).ToList();

        Assert.False(await PlatformPageEnsure.RunAsync(db, tenant, config, logger));

        var after = await db.SitePages.AsNoTracking().Include(p => p.Sections)
            .FirstAsync(p => p.Slug == "platform");
        var added = after.Sections.Single(s => s.Key == "price");
        Assert.False(added.IsPublished);
        Assert.Equal(string.Empty, added.Title);

        // Nothing that was already on the page was edited, and its order is the order it had.
        Assert.Equal(before, after.Sections.Where(s => s.Key != "price").OrderBy(s => s.SortOrder)
            .Select(s => (s.Key, s.Title, s.IsPublished)).ToList());
    }

    [Fact]
    public async Task A_removed_item_takes_its_translations_with_it()
    {
        using var api = new Api(_factory);

        // One testimonial with an Arabic quote.
        var sections = await SectionsAsync(api);
        Section(sections, "gate-gets")["items"] = new List<Dictionary<string, object?>>
        {
            new()
            {
                ["media"] = new Dictionary<string, object?> { ["type"] = null, ["url"] = null, ["posterUrl"] = null },
                ["translations"] = new Dictionary<string, object?>
                {
                    ["en"] = new Dictionary<string, object?> { ["title"] = "Listings on your own site", ["body"] = "With their media." },
                    ["ar"] = new Dictionary<string, object?> { ["title"] = "وحدات على موقعك" }
                }
            }
        };
        Assert.True((await SaveAsync(api, sections)).IsSuccessStatusCode);

        // It is gone, and a new item written into the same block does not inherit its Arabic.
        var again = await SectionsAsync(api);
        Section(again, "gate-gets")["items"] = new List<Dictionary<string, object?>>
        {
            new()
            {
                ["media"] = new Dictionary<string, object?> { ["type"] = null, ["url"] = null, ["posterUrl"] = null },
                ["translations"] = new Dictionary<string, object?>
                {
                    ["en"] = new Dictionary<string, object?> { ["title"] = "A different point" }
                }
            }
        };
        var save = await SaveAsync(api, again);
        Assert.True(save.IsSuccessStatusCode, await save.TextAsync());

        var page = await PublicAsync(api, "ar");
        var block = page.GetProperty("sections").EnumerateArray()
            .Single(s => s.GetProperty("key").GetString() == "gate-gets");
        var item = block.GetProperty("items").EnumerateArray().Single();
        Assert.Equal("A different point", item.GetProperty("text").GetProperty("title").GetString());
    }

    [Theory]
    [InlineData("manager")]
    [InlineData("sales")]
    [InlineData("editor")]
    public async Task Only_the_operator_writes_the_page(string who)
    {
        using var api = new Api(_factory);
        var token = who switch
        {
            "manager" => _factory.ManagerToken,
            "sales" => _factory.SalesToken,
            _ => _factory.EditorToken
        };

        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.GetAsync("/api/platform/page", token, ApiFactory.AlphaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.PutAsync("/api/platform/page", new { sections = Array.Empty<object>() }, token, ApiFactory.AlphaSlug)).StatusCode);

        // Refusing the write does not close the page itself.
        Assert.Equal(HttpStatusCode.OK,
            (await api.GetAsync("/api/content/platform/page", null, ApiFactory.AlphaSlug)).StatusCode);
    }

    [Fact]
    public async Task The_write_and_its_read_refuse_a_caller_with_no_token()
    {
        using var api = new Api(_factory);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await api.GetAsync("/api/platform/page", null, ApiFactory.AlphaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await api.PutAsync("/api/platform/page", new { sections = Array.Empty<object>() }, null, ApiFactory.AlphaSlug)).StatusCode);
    }

    [Fact]
    public async Task A_bad_page_is_refused_and_writes_nothing()
    {
        using var api = new Api(_factory);
        var before = await SectionsAsync(api);
        var heroTitleBefore = (string?)Fields(Section(before, "hero"), "en")["title"];

        async Task Refused(List<Dictionary<string, object?>> sections, string because)
        {
            var response = await SaveAsync(api, sections);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains(because, await response.TextAsync(), StringComparison.OrdinalIgnoreCase);
        }

        // A block that is not on this page.
        var sections = await SectionsAsync(api);
        Fields(Section(sections, "hero"), "en")["title"] = "Written before the refusal";
        sections[0]["id"] = Guid.NewGuid().ToString();
        await Refused(sections, "is not a block on this page");

        // A kind the page does not have.
        sections = await SectionsAsync(api);
        Fields(Section(sections, "hero"), "en")["title"] = "Written before the refusal";
        Section(sections, "hero")["kind"] = "carousel-of-doom";
        await Refused(sections, "kind");

        // A language this site does not run.
        sections = await SectionsAsync(api);
        Fields(Section(sections, "hero"), "en")["title"] = "Written before the refusal";
        ((Dictionary<string, object?>)((Dictionary<string, object?>)Section(sections, "hero")["translations"]!)!)["zz"] =
            new Dictionary<string, object?> { ["title"] = "x" };
        await Refused(sections, "not a language this site runs");

        // A field the block does not carry.
        sections = await SectionsAsync(api);
        Fields(Section(sections, "hero"), "en")["title"] = "Written before the refusal";
        Fields(Section(sections, "hero"), "en")["nonsense"] = "x";
        await Refused(sections, "is not a field this block carries");

        // An item link that is not a path, an anchor or an http(s) address.
        sections = await SectionsAsync(api);
        Fields(Section(sections, "hero"), "en")["title"] = "Written before the refusal";
        Section(sections, "hero")["items"] = new List<Dictionary<string, object?>>
        {
            new()
            {
                ["url"] = "javascript:alert(1)",
                ["media"] = new Dictionary<string, object?> { ["type"] = null, ["url"] = null, ["posterUrl"] = null },
                ["translations"] = new Dictionary<string, object?> { ["en"] = new Dictionary<string, object?> { ["title"] = "x" } }
            }
        };
        await Refused(sections, "must be a path, an anchor or an http(s) link");

        // A media type the page cannot render, and a video with no url.
        sections = await SectionsAsync(api);
        Fields(Section(sections, "hero"), "en")["title"] = "Written before the refusal";
        Section(sections, "hero")["media"] = new Dictionary<string, object?> { ["type"] = "hologram", ["url"] = "/x.mp4", ["posterUrl"] = null };
        await Refused(sections, "media");

        // Nothing above was written: the hero still carries the words it had.
        var after = await SectionsAsync(api);
        Assert.Equal(heroTitleBefore, (string?)Fields(Section(after, "hero"), "en")["title"]);
    }
}
