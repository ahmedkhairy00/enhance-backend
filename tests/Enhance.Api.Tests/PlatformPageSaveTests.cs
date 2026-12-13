using System.Net;
using System.Text.Json;
using Enhance.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Saving the page from the console, on a page that is not perfect.
///
/// Two blocks can end up carrying keys that are the same but for their case: the unique index is per page and the
/// database's collation decides whether it can see the difference. The write must not throw on that - a person in the
/// console has no field for a key and nothing to repair it with - so the later block moves to a free key, keeps its
/// words, and the answer says which block moved.
///
/// The answer is also the page itself, in the shape the read returns it. The console draws what it saved from that
/// body, so a body that carries a count instead of the blocks leaves the screen holding a number.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class PlatformPageSaveTests
{
    private readonly ApiFactory _factory;

    public PlatformPageSaveTests(ApiFactory factory) => _factory = factory;

    private async Task<JsonElement> ConsolePageAsync(Api api)
    {
        var read = await api.GetAsync("/api/platform/page", _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        return await read.BodyAsync();
    }

    private static object Payload(JsonElement page) => new
    {
        slug = page.GetProperty("slug").GetString(),
        sections = page.GetProperty("sections").EnumerateArray().Select(section => new
        {
            id = section.GetProperty("id").GetString(),
            key = section.GetProperty("key").GetString(),
            kind = section.GetProperty("kind").GetString(),
            isVisible = section.GetProperty("isVisible").GetBoolean(),
            media = section.GetProperty("media"),
            translations = section.GetProperty("translations"),
            items = section.GetProperty("items").EnumerateArray().Select(item => new
            {
                id = item.GetProperty("id").GetString(),
                media = item.GetProperty("media"),
                translations = item.GetProperty("translations")
            }).ToArray()
        }).ToArray()
    };

    [Fact]
    public async Task A_page_whose_own_keys_clash_saves_and_the_later_block_moves_to_a_free_key()
    {
        using var api = new Api(_factory);
        var before = await ConsolePageAsync(api);
        var sections = before.GetProperty("sections").EnumerateArray().ToList();
        Assert.True(sections.Count >= 2, "the seeded page carries its blocks");

        var firstKey = sections[0].GetProperty("key").GetString()!;
        var secondId = Guid.Parse(sections[1].GetProperty("id").GetString()!);
        var secondKey = sections[1].GetProperty("key").GetString()!;

        // The state the live database can hold and a case-insensitive one cannot: two blocks whose keys differ only by
        // their case. It is written straight to the row because no route will produce it.
        var clashingKey = firstKey.ToUpperInvariant();
        try
        {
            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var row = await db.SiteSections.FirstAsync(s => s.Id == secondId);
                row.Key = clashingKey;
                await db.SaveChangesAsync();
            }

            var page = await ConsolePageAsync(api);
            var saved = await api.SendAsync(HttpMethod.Put, "/api/platform/page", Payload(page),
                _factory.OperatorToken, ApiFactory.AlphaSlug);

            Assert.True(saved.IsSuccessStatusCode, await saved.TextAsync());
            var moved = Assert.Single((await saved.BodyAsync()).GetProperty("reassigned").EnumerateArray());
            Assert.Equal(clashingKey, moved.GetProperty("from").GetString());
            Assert.Equal($"{clashingKey}-2", moved.GetProperty("to").GetString());

            var after = (await ConsolePageAsync(api)).GetProperty("sections").EnumerateArray().ToList();
            Assert.Equal(sections.Count, after.Count);
            Assert.Equal(after.Count,
                after.Select(s => s.GetProperty("key").GetString()).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        }
        finally
        {
            // Put the page back the way the rest of the suite expects to find it.
            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var row = await db.SiteSections.FirstAsync(s => s.Id == secondId);
            row.Key = secondKey;
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task The_write_answers_with_the_page_it_saved_not_with_a_count()
    {
        using var api = new Api(_factory);
        var page = await ConsolePageAsync(api);

        var saved = await api.SendAsync(HttpMethod.Put, "/api/platform/page", Payload(page),
            _factory.OperatorToken, ApiFactory.AlphaSlug);

        Assert.True(saved.IsSuccessStatusCode, await saved.TextAsync());
        var body = await saved.BodyAsync();
        var written = body.GetProperty("sections");
        Assert.Equal(JsonValueKind.Array, written.ValueKind);
        Assert.Equal(
            page.GetProperty("sections").EnumerateArray().Select(s => s.GetProperty("key").GetString()).ToList(),
            written.EnumerateArray().Select(s => s.GetProperty("key").GetString()).ToList());
        Assert.True(body.TryGetProperty("updatedAt", out _));
        Assert.True(written.EnumerateArray().First().TryGetProperty("translations", out _));
    }
}
