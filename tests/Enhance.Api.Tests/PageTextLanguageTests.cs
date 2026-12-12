using System.Net;
using System.Text.Json;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The console edits a page one language at a time: a dropdown names the language, and every save carries it. The
/// read behind that screen used to ignore the language entirely and answer with the stored default-language text, so
/// an owner writing Arabic was reading English over his own words. This asserts the read answers in the language it
/// is asked for, and still answers with the default when it is asked for nothing.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class PageTextLanguageTests
{
    private readonly ApiFactory _factory;

    public PageTextLanguageTests(ApiFactory factory) => _factory = factory;

    private static (Guid Id, string Body) ThirdHeroCaption(JsonElement page)
    {
        var sections = page.GetProperty("sections");
        var hero = sections.EnumerateArray().First(s => s.GetProperty("key").GetString() == "hero");
        var items = hero.GetProperty("items");
        var third = items.EnumerateArray().ElementAt(2);
        return (third.GetProperty("id").GetGuid(), third.GetProperty("body").GetString() ?? string.Empty);
    }

    [Fact]
    public async Task The_page_read_answers_in_the_language_it_is_asked_for()
    {
        using var api = new Api(_factory);
        var english = await (await api.GetAsync("/api/admin/content/pages/home", _factory.ManagerToken)).BodyAsync();
        var arabic = await (await api.GetAsync("/api/admin/content/pages/home?lang=ar", _factory.ManagerToken)).BodyAsync();

        var (_, englishBody) = ThirdHeroCaption(english);
        var (_, arabicBody) = ThirdHeroCaption(arabic);

        Assert.False(string.IsNullOrWhiteSpace(englishBody));
        Assert.False(string.IsNullOrWhiteSpace(arabicBody));
        Assert.NotEqual(englishBody, arabicBody);
        Assert.Contains(arabicBody, character => character >= '\u0600' && character <= '\u06FF');
    }

    [Fact]
    public async Task Without_a_language_the_page_read_answers_with_the_default_language()
    {
        using var api = new Api(_factory);
        var plain = await (await api.GetAsync("/api/admin/content/pages/home", _factory.ManagerToken)).BodyAsync();
        var asked = await (await api.GetAsync("/api/admin/content/pages/home?lang=en", _factory.ManagerToken)).BodyAsync();

        Assert.Equal(ThirdHeroCaption(plain).Body, ThirdHeroCaption(asked).Body);
    }

    [Fact]
    public async Task A_language_the_page_has_no_row_for_falls_back_to_the_default_text()
    {
        using var api = new Api(_factory);
        var english = await (await api.GetAsync("/api/admin/content/pages/home", _factory.ManagerToken)).BodyAsync();
        var italian = await (await api.GetAsync("/api/admin/content/pages/home?lang=it", _factory.ManagerToken)).BodyAsync();

        // Italian is not a language this workspace runs, so the read answers the default rather than nothing.
        Assert.False(string.IsNullOrWhiteSpace(ThirdHeroCaption(italian).Body));
        Assert.Equal(ThirdHeroCaption(english).Body, ThirdHeroCaption(italian).Body);
    }
}
