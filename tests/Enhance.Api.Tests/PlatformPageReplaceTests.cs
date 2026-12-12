using System.Net;
using System.Text.Json;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Loading a whole page in one request.
///
/// The console edits a page that is already there: it sends the blocks it has, and an id that is not on the page is
/// refused. That is right for an editor and useless for a page written somewhere else and approved before it was ever
/// loaded. mode=replace is the second door: the payload is the page, so a block whose id is new is created, one that
/// exists is updated, and one the payload does not carry is removed.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class PlatformPageReplaceTests
{
    private readonly ApiFactory _factory;

    public PlatformPageReplaceTests(ApiFactory factory) => _factory = factory;

    private async Task<(JsonElement Hero, JsonElement Victim, int Count)> PageAsync(Api api)
    {
        var read = await api.GetAsync("/api/platform/page", _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        var body = await read.BodyAsync();
        var sections = body.GetProperty("sections").EnumerateArray().ToList();
        var hero = sections.First(s => s.GetProperty("kind").GetString() == "hero");
        var victim = sections.First(s => s.GetProperty("kind").GetString() != "hero");
        return (hero, victim, sections.Count);
    }

    [Fact]
    public async Task A_whole_page_is_loaded_so_a_new_block_is_created_an_existing_one_updated_and_a_missing_one_removed()
    {
        using var api = new Api(_factory);
        var (hero, victim, before) = await PageAsync(api);

        var payload = new
        {
            sections = new object[]
            {
                new
                {
                    id = hero.GetProperty("id").GetString(),
                    key = hero.GetProperty("key").GetString(),
                    kind = "hero",
                    isVisible = true,
                    translations = new Dictionary<string, Dictionary<string, string?>>
                    {
                        ["en"] = new() { ["title"] = "Probe hero title" }
                    }
                },
                new
                {
                    // An id this product has never seen, the way a page written elsewhere carries its own.
                    id = "s-probe-new",
                    key = "probe-block",
                    kind = "richtext",
                    isVisible = true,
                    translations = new Dictionary<string, Dictionary<string, string?>>
                    {
                        ["en"] = new() { ["title"] = "A block the page did not have", ["body"] = "Written in the payload." }
                    },
                    items = new object[]
                    {
                        new
                        {
                            id = "i-probe-1",
                            translations = new Dictionary<string, Dictionary<string, string?>>
                            {
                                ["en"] = new() { ["title"] = "An item the block did not have" }
                            }
                        }
                    }
                }
            }
        };

        var replaced = await api.SendAsync(HttpMethod.Put, "/api/platform/page?mode=replace", payload,
            _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.True(replaced.IsSuccessStatusCode, await replaced.TextAsync());
        var result = await replaced.BodyAsync();
        Assert.Contains(result.GetProperty("removedKeys").EnumerateArray(),
            k => k.GetString() == victim.GetProperty("key").GetString());

        var after = await api.GetAsync("/api/platform/page", _factory.OperatorToken, ApiFactory.AlphaSlug);
        var sections = (await after.BodyAsync()).GetProperty("sections").EnumerateArray().ToList();

        // The payload is the page: the hero it carried, the block it created, and nothing else.
        Assert.Equal(2, sections.Count);
        var loadedHero = Assert.Single(sections.Where(s => s.GetProperty("kind").GetString() == "hero"));
        Assert.Equal("Probe hero title", loadedHero.GetProperty("translations").GetProperty("en")
            .GetProperty("title").GetString());
        var created = Assert.Single(sections.Where(s => s.GetProperty("key").GetString() == "probe-block"));
        Assert.Single(created.GetProperty("items").EnumerateArray());
        Assert.DoesNotContain(sections, s => s.GetProperty("key").GetString() == victim.GetProperty("key").GetString());
        Assert.True(before >= 2);
    }

    [Fact]
    public async Task Without_the_mode_an_unknown_id_is_still_refused_so_the_console_behaves_as_it_did()
    {
        using var api = new Api(_factory);
        var (hero, _, _) = await PageAsync(api);

        var payload = new
        {
            sections = new object[]
            {
                new
                {
                    id = hero.GetProperty("id").GetString(),
                    translations = new Dictionary<string, Dictionary<string, string?>> { ["en"] = new() { ["title"] = "x" } }
                },
                new
                {
                    id = "s-not-on-the-page",
                    kind = "richtext",
                    translations = new Dictionary<string, Dictionary<string, string?>> { ["en"] = new() { ["title"] = "y" } }
                }
            }
        };

        var refused = await api.SendAsync(HttpMethod.Put, "/api/platform/page", payload, _factory.OperatorToken,
            ApiFactory.AlphaSlug);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("not a block on this page",
            (await refused.BodyAsync()).GetProperty("detail").GetString()!);
    }

    [Fact]
    public async Task A_non_operator_cannot_load_a_page()
    {
        using var api = new Api(_factory);

        var refused = await api.SendAsync(HttpMethod.Put, "/api/platform/page?mode=replace",
            new { sections = Array.Empty<object>() }, _factory.SalesToken, ApiFactory.AlphaSlug);

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }
}
