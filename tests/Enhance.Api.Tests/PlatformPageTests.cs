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
    public async Task The_page_a_browser_keeps_carries_an_etag_and_revalidates_to_a_304()
    {
        using var api = new Api(_factory);
        var first = await api.GetAsync("/api/content/platform/page?lang=ar", null, ApiFactory.AlphaSlug);

        Assert.NotNull(first.Headers.ETag);
        var cacheControl = first.Headers.CacheControl;
        Assert.NotNull(cacheControl);
        Assert.True(cacheControl!.Public, "A page a browser may keep has to say so.");
        Assert.True(cacheControl.MaxAge is { TotalSeconds: > 0 }, "The page carries no lifetime.");
        Assert.True(cacheControl.MaxAge!.Value.TotalSeconds <= 60,
            "He edits this page in the console and publishes by hand, so it must not be kept for long.");

        // The tag is a hash of the bytes, so a different language cannot match it: an Arabic document must never
        // answer an English revalidation.
        var english = await api.GetAsync("/api/content/platform/page?lang=en", null, ApiFactory.AlphaSlug);
        Assert.NotNull(english.Headers.ETag);
        Assert.NotEqual(first.Headers.ETag!.Tag, english.Headers.ETag!.Tag);

        // And the answer says what it varies on, or a cache in front of it would serve one workspace's page to another.
        Assert.Contains("X-Tenant", first.Headers.Vary);

        var repeat = new HttpRequestMessage(HttpMethod.Get, "/api/content/platform/page?lang=ar");
        repeat.Headers.Host = $"{ApiFactory.AlphaSlug}.runasp.net";
        repeat.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        using var client = _factory.CreateClient();
        var second = await client.SendAsync(repeat);

        Assert.Equal(HttpStatusCode.NotModified, second.StatusCode);
        Assert.Empty(await second.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_languages_answer_is_cached_the_same_way_the_frame_and_the_page_are()
    {
        using var api = new Api(_factory);
        var first = await api.GetAsync("/api/content/languages", null, ApiFactory.AlphaSlug);

        Assert.NotNull(first.Headers.ETag);
        Assert.True(first.Headers.CacheControl?.Public, "A content answer a browser may keep has to say so.");
        Assert.Contains("X-Tenant", first.Headers.Vary);

        var repeat = new HttpRequestMessage(HttpMethod.Get, "/api/content/languages");
        repeat.Headers.Host = $"{ApiFactory.AlphaSlug}.runasp.net";
        repeat.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        using var client = _factory.CreateClient();
        var second = await client.SendAsync(repeat);

        Assert.Equal(HttpStatusCode.NotModified, second.StatusCode);
        Assert.Empty(await second.Content.ReadAsStringAsync());
    }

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

    /// <summary>
    /// The pass creates the page and then keeps its hands off it. A block added to the product after a page exists is
    /// not slipped onto that page by a start: the console is where a block appears, in front of the person deciding.
    /// </summary>
    [Fact]
    public async Task A_page_that_already_exists_is_left_exactly_as_it_is()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var tenant = scope.ServiceProvider.GetRequiredService<ITenantContext>();
        var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("platform-page-test");

        var before = await SnapshotAsync(db);

        Assert.False(await PlatformPageEnsure.RunAsync(db, tenant, config, logger));
        Assert.Equal(before, await SnapshotAsync(db));

        // And a block that is missing stays missing: no start puts back a block somebody removed.
        var page = await db.SitePages.Include(p => p.Sections).FirstAsync(p => p.Slug == "platform");
        var price = page.Sections.Single(s => s.Key == "price");
        db.SiteSections.Remove(price);
        await db.SaveChangesAsync();

        Assert.False(await PlatformPageEnsure.RunAsync(db, tenant, config, logger));

        var after = await db.SitePages.AsNoTracking().Include(p => p.Sections)
            .FirstAsync(p => p.Slug == "platform");
        Assert.DoesNotContain(after.Sections, s => s.Key == "price");

        // Put the page back the way the rest of this class expects to find it.
        db.SiteSections.Add(new Enhance.Api.Domain.SiteSection
        {
            TenantId = price.TenantId, PageId = price.PageId, Key = "price", Kind = price.Kind,
            SortOrder = price.SortOrder, Title = string.Empty, IsPublished = false
        });
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// A fresh database gets the whole page without seeding being on at the host: the pass writes every block the copy
    /// table names, so a deployment that switched seeding off still has a front door with something behind it.
    /// </summary>
    [Fact]
    public async Task A_workspace_with_no_platform_page_gets_every_block_on_the_first_start()
    {
        using var api = new Api(_factory);
        var slug = await SignupWorkspaceAsync(api);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var tenant = scope.ServiceProvider.GetRequiredService<ITenantContext>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("platform-page-test");
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Tenancy:DefaultSlug"] = slug
        }).Build();

        Assert.True(await PlatformPageEnsure.RunAsync(db, tenant, config, logger));

        var canonical = PlatformCopy.BuildPage((_, _, _, _, _) => { }).Sections.Select(s => s.Key).ToList();
        var page = await db.SitePages.AsNoTracking().Include(p => p.Sections)
            .FirstAsync(p => p.Slug == "platform" && p.TenantId == tenant.TenantId);
        Assert.Equal(canonical, page.Sections.OrderBy(s => s.SortOrder).Select(s => s.Key).ToList());
        Assert.Contains("price", page.Sections.Select(s => s.Key));

        // The second start finds the page and writes nothing.
        Assert.False(await PlatformPageEnsure.RunAsync(db, tenant, config, logger));
    }

    /// <summary>Everything about the page that a pass could change, so "left alone" is a comparison and not a claim.</summary>
    private static async Task<List<string>> SnapshotAsync(AppDbContext db) =>
        (await db.SitePages.AsNoTracking().Include(p => p.Sections).ThenInclude(s => s.Items)
                .FirstAsync(p => p.Slug == "platform"))
            .Sections.OrderBy(s => s.SortOrder)
            .Select(s => $"{s.Key}|{s.Kind}|{s.SortOrder}|{s.IsPublished}|{s.Title}|{s.Body}|{s.Items.Count}")
            .ToList();

    /// <summary>A workspace of its own, so a page created by a pass cannot disturb the one the other tests read.</summary>
    private async Task<string> SignupWorkspaceAsync(Api api)
    {
        var response = await api.PostAsync("/api/auth/signup", new
        {
            companyName = $"Page {Guid.NewGuid():N}",
            fullName = "Page Owner",
            email = $"page-{Guid.NewGuid():N}@example.local",
            password = "Pass-1234"
        });
        Assert.True(response.IsSuccessStatusCode, await response.TextAsync());
        return (await response.BodyAsync()).GetProperty("tenantSlug").GetString()!;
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

    // ---------------------------------------------------------------- adding and removing blocks

    private async Task<JsonElement> AddAsync(Api api, object addBlock)
    {
        var response = await api.PutAsync("/api/platform/page", new { addBlock }, _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.True(response.IsSuccessStatusCode, await response.TextAsync());
        return (await response.BodyAsync()).GetProperty("added");
    }

    private Task<HttpResponseMessage> RemoveAsync(Api api, string key, bool? confirm = true) =>
        api.PutAsync("/api/platform/page", new { removeBlock = new { key, confirm } }, _factory.OperatorToken,
            ApiFactory.AlphaSlug);

    private async Task<JsonElement> ConsoleAsync(Api api) =>
        await (await api.GetAsync("/api/platform/page", _factory.OperatorToken, ApiFactory.AlphaSlug)).BodyAsync();

    [Fact]
    public async Task A_block_is_added_where_the_console_asks_and_starts_off_and_empty()
    {
        using var api = new Api(_factory);
        var before = (await ConsoleAsync(api)).GetProperty("sections").EnumerateArray()
            .Select(s => s.GetProperty("key").GetString()!).ToList();

        var added = await AddAsync(api, new { kind = "richtext", afterKey = "who" });
        try
        {
            Assert.Equal("richtext", added.GetProperty("kind").GetString());
            Assert.Equal("richtext", added.GetProperty("key").GetString());
            Assert.Equal(before.IndexOf("who") + 1, added.GetProperty("sortOrder").GetInt32());

            var console = await ConsoleAsync(api);
            var sections = console.GetProperty("sections").EnumerateArray().ToList();
            var keys = sections.Select(s => s.GetProperty("key").GetString()!).ToList();
            Assert.Equal(before.IndexOf("who") + 1, keys.IndexOf("richtext"));
            // Every block that was there is still there, in the order it was in.
            Assert.Equal(before, keys.Where(k => k != "richtext").ToList());

            var block = sections.Single(s => s.GetProperty("key").GetString() == "richtext");
            Assert.False(block.GetProperty("isVisible").GetBoolean());
            Assert.Equal(string.Empty, block.GetProperty("translations").GetProperty("en").GetProperty("title").GetString());
            Assert.Empty(block.GetProperty("items").EnumerateArray());

            // Nothing appears on the public page until it is written and switched on.
            var page = await PublicAsync(api);
            Assert.DoesNotContain(page.GetProperty("sections").EnumerateArray(),
                s => s.GetProperty("key").GetString() == "richtext");
        }
        finally
        {
            Assert.True((await RemoveAsync(api, "richtext")).IsSuccessStatusCode);
        }

        var after = (await ConsoleAsync(api)).GetProperty("sections").EnumerateArray()
            .Select(s => s.GetProperty("key").GetString()!).ToList();
        Assert.Equal(before, after);
    }

    /// <summary>
    /// The two layouts the platform's own page draws are kinds the write accepts, so a block can be created with
    /// either and survive a save. In every other way they are ordinary blocks: they start off and empty, they take
    /// words like any block, and the console removes them the same way.
    /// </summary>
    [Fact]
    public async Task A_showcase_block_and_a_pinned_block_are_kinds_the_write_accepts()
    {
        using var api = new Api(_factory);
        var keys = new List<string>();
        try
        {
            var showcase = await AddAsync(api, new { kind = "showcase", afterKey = "day" });
            keys.Add(showcase.GetProperty("key").GetString()!);
            Assert.Equal("showcase", showcase.GetProperty("kind").GetString());
            Assert.Equal("showcase", showcase.GetProperty("key").GetString());

            var pinned = await AddAsync(api, new { kind = "pinned", afterKey = "day" });
            keys.Add(pinned.GetProperty("key").GetString()!);
            Assert.Equal("pinned", pinned.GetProperty("kind").GetString());
            Assert.Equal("pinned", pinned.GetProperty("key").GetString());

            // Both start off and empty, like every other block the console adds.
            var console = (await ConsoleAsync(api)).GetProperty("sections").EnumerateArray().ToList();
            foreach (var key in keys)
            {
                var row = console.Single(s => s.GetProperty("key").GetString() == key);
                Assert.False(row.GetProperty("isVisible").GetBoolean());
                Assert.Equal(string.Empty,
                    row.GetProperty("translations").GetProperty("en").GetProperty("title").GetString());
            }

            // Words on both, switched on, saved: each comes back with the kind it was created with.
            var sections = await SectionsAsync(api);
            Fields(Section(sections, "showcase"), "en")["title"] = "A picture and a line";
            Fields(Section(sections, "pinned"), "en")["title"] = "The building, held still";
            Section(sections, "showcase")["isVisible"] = true;
            Section(sections, "pinned")["isVisible"] = true;
            var save = await SaveAsync(api, sections);
            Assert.True(save.IsSuccessStatusCode, await save.TextAsync());

            var page = (await PublicAsync(api)).GetProperty("sections").EnumerateArray().ToList();
            var showcaseRow = page.Single(s => s.GetProperty("key").GetString() == "showcase");
            Assert.Equal("showcase", showcaseRow.GetProperty("kind").GetString());
            Assert.Equal("A picture and a line", showcaseRow.GetProperty("text").GetProperty("title").GetString());
            var pinnedRow = page.Single(s => s.GetProperty("key").GetString() == "pinned");
            Assert.Equal("pinned", pinnedRow.GetProperty("kind").GetString());
            Assert.Equal("The building, held still", pinnedRow.GetProperty("text").GetProperty("title").GetString());
        }
        finally
        {
            foreach (var key in keys) Assert.True((await RemoveAsync(api, key)).IsSuccessStatusCode);
        }
    }

    [Fact]
    public async Task A_removed_block_takes_its_words_and_its_items_with_it()
    {
        using var api = new Api(_factory);
        var added = await AddAsync(api, new { kind = "gallery", afterKey = "day" });
        var key = added.GetProperty("key").GetString()!;
        var id = added.GetProperty("id").GetGuid();

        // Give it words in two languages and one item, the way the console would.
        var sections = await SectionsAsync(api);
        var block = Section(sections, key);
        Fields(block, "en")["title"] = "A block to remove";
        Fields(block, "ar")["title"] = "بلوك للحذف";
        block["items"] = new List<Dictionary<string, object?>>
        {
            new()
            {
                ["url"] = "/properties",
                ["media"] = new Dictionary<string, object?> { ["type"] = null, ["url"] = null, ["posterUrl"] = null },
                ["translations"] = new Dictionary<string, object?>
                {
                    ["en"] = new Dictionary<string, object?> { ["title"] = "One item" }
                }
            }
        };
        Assert.True((await SaveAsync(api, sections)).IsSuccessStatusCode);

        var removed = await RemoveAsync(api, key);
        Assert.True(removed.IsSuccessStatusCode, await removed.TextAsync());
        Assert.Equal(key, (await removed.BodyAsync()).GetProperty("removed").GetString());

        var console = await ConsoleAsync(api);
        var remaining = console.GetProperty("sections").EnumerateArray().ToList();
        Assert.DoesNotContain(remaining, s => s.GetProperty("key").GetString() == key);
        // The page is numbered from zero with no gap where the block was.
        Assert.Equal(Enumerable.Range(0, remaining.Count), remaining.Select(s => s.GetProperty("sortOrder").GetInt32()));

        // Nothing of it is left in the database: not the block, not its item, not their translations.
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.SiteSections.AnyAsync(s => s.Id == id));
        Assert.Empty(await db.Translations.Where(t => t.EntityKey == id.ToString()).ToListAsync());
    }

    [Fact]
    public async Task Removing_a_block_needs_the_second_click_and_the_hero_is_never_removable()
    {
        using var api = new Api(_factory);

        // Without the confirm nothing happens at all.
        var unconfirmed = await RemoveAsync(api, "who", confirm: null);
        Assert.Equal(HttpStatusCode.BadRequest, unconfirmed.StatusCode);
        Assert.Contains("confirm", (await unconfirmed.TextAsync()).ToLowerInvariant());
        Assert.Contains("who", (await ConsoleAsync(api)).GetProperty("sections").EnumerateArray()
            .Select(s => s.GetProperty("key").GetString()));

        // The hero is the page's first screen and the words it is named from, so it is edited or switched off instead.
        var hero = await RemoveAsync(api, "hero");
        Assert.Equal(HttpStatusCode.BadRequest, hero.StatusCode);
        Assert.Contains("hero", (await hero.TextAsync()).ToLowerInvariant());
        Assert.Contains("hero", (await ConsoleAsync(api)).GetProperty("sections").EnumerateArray()
            .Select(s => s.GetProperty("key").GetString()));

        // And the console is told which blocks may go, so it can leave that button out rather than fail on it.
        var sections = (await ConsoleAsync(api)).GetProperty("sections").EnumerateArray().ToList();
        Assert.False(sections.Single(s => s.GetProperty("key").GetString() == "hero").GetProperty("canRemove").GetBoolean());
        Assert.True(sections.Single(s => s.GetProperty("key").GetString() == "who").GetProperty("canRemove").GetBoolean());
    }

    [Fact]
    public async Task The_console_is_told_which_kinds_it_may_add()
    {
        using var api = new Api(_factory);
        var kinds = (await ConsoleAsync(api)).GetProperty("kinds").EnumerateArray().Select(k => k.GetString()).ToList();

        // Every kind the page can render, with the ones the seeded page already uses among them.
        Assert.Contains("hero", kinds);
        Assert.Contains("richtext", kinds);
        Assert.Contains("gallery", kinds);
        // The two layouts the platform's own page draws, so a block can be created with either.
        Assert.Contains("showcase", kinds);
        Assert.Contains("pinned", kinds);
        Assert.Equal(14, kinds.Count);
    }

    [Fact]
    public async Task A_block_action_is_checked_before_anything_is_written()
    {
        using var api = new Api(_factory);
        var before = await PageShapeAsync(api);

        // One action per request.
        var both = await api.PutAsync("/api/platform/page", new
        {
            addBlock = new { kind = "richtext" },
            removeBlock = new { key = "who", confirm = true }
        }, _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.BadRequest, both.StatusCode);
        Assert.Contains("one block action", (await both.TextAsync()).ToLowerInvariant());

        // A kind the page cannot render, a position that is not a block, a key already taken, a key that is not a key.
        foreach (var addBlock in new object[]
                 {
                     new { kind = "carousel" },
                     new { kind = "richtext", afterKey = "nowhere" },
                     new { kind = "richtext", key = "hero" },
                     new { kind = "richtext", key = "Not A Key" }
                 })
        {
            var refused = await api.PutAsync("/api/platform/page", new { addBlock }, _factory.OperatorToken,
                ApiFactory.AlphaSlug);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }

        // A block cannot be edited and removed in the same request.
        var sections = await SectionsAsync(api);
        var clash = await api.PutAsync("/api/platform/page", new
        {
            sections,
            removeBlock = new { key = "who", confirm = true }
        }, _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.BadRequest, clash.StatusCode);
        Assert.Contains("edit a block and remove it", await clash.TextAsync());

        // None of it wrote anything.
        Assert.Equal(before, await PageShapeAsync(api));
    }

    private static async Task<List<string>> PageShapeAsync(Api api)
    {
        var page = await (await api.GetAsync("/api/content/platform/page", null, ApiFactory.AlphaSlug)).BodyAsync();
        return page.GetProperty("sections").EnumerateArray()
            .Select(s => $"{s.GetProperty("key").GetString()}|{s.GetProperty("sortOrder").GetInt32()}")
            .ToList();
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
