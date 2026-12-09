using System.Net;
using System.Text.Json;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The platform's own landing page and "what we offer" page, read the way a visitor reads them: the public content
/// route, in each of the five languages. The seed writes every line of both pages in five languages, and the point of
/// these tests is that a line which has a translation in the database actually reaches the page, including the one
/// piece of copy that lives inside a section's settings rather than in a column of its own.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class LandingCopyTests
{
    private readonly ApiFactory _factory;

    public LandingCopyTests(ApiFactory factory) => _factory = factory;

    private static readonly string[] OtherLanguages = { "ar", "es", "fr", "de" };

    /// <summary>
    /// Words that are spelled the same in English and in the language beside it, so an identical value is a correct
    /// translation rather than a fallback. Kept by hand and deliberately short: anything added here is a claim that
    /// the word really is right in that language, not a way to quiet the test.
    /// </summary>
    private static readonly Dictionary<string, string[]> SameWord = new()
    {
        ["fr"] = new[] { "CLIENTS", "CONTACT" }
    };

    private async Task<JsonElement> PageAsync(Api api, string slug, string lang)
    {
        var response = await api.GetAsync($"/api/content/pages/{slug}?lang={lang}", slug: ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.BodyAsync();
    }

    [Fact]
    public async Task The_hero_second_button_is_written_in_every_language()
    {
        using var api = new Api(_factory);
        var english = await PageAsync(api, "home", "en");
        Assert.Contains("Talk to us", Hero(english).GetProperty("dataJson").GetString());

        foreach (var lang in OtherLanguages)
        {
            var page = await PageAsync(api, "home", lang);
            var settings = Hero(page).GetProperty("dataJson").GetString()!;
            Assert.DoesNotContain("Talk to us", settings);
            var label = JsonDocument.Parse(settings).RootElement.GetProperty("secondaryLabel").GetString();
            Assert.False(string.IsNullOrWhiteSpace(label), $"{lang} has no label on the hero's second button");
        }
    }

    /// <summary>
    /// The second button's label is the one label on the page that is not a column of its own, so the projection has to
    /// carry it out of the section's settings and then look it up like every other label. Read here in the languages
    /// whose words are nothing like the English one, because that is what tells a real translation from the default
    /// language falling through, and in English to show the settings are still what the page falls back on.
    /// </summary>
    [Theory]
    [InlineData("en", "Talk to us")]
    [InlineData("ar", "تحدث إلينا")]
    [InlineData("de", "Sprechen Sie mit uns")]
    public async Task The_hero_second_button_reaches_the_page_in_its_own_language(string lang, string expected)
    {
        using var api = new Api(_factory);
        var page = await PageAsync(api, "home", lang);
        Assert.Equal(expected, Hero(page).GetProperty("secondaryLabel").GetString());
    }

    [Theory]
    [InlineData("home")]
    [InlineData("offering")]
    public async Task Neither_page_carries_an_English_sentence_in_the_other_languages(string slug)
    {
        using var api = new Api(_factory);
        var english = await PageAsync(api, slug, "en");
        var englishText = CopyFields(english);

        foreach (var lang in OtherLanguages)
        {
            var page = await PageAsync(api, slug, lang);
            var translated = CopyFields(page);
            var allowed = SameWord.TryGetValue(lang, out var words) ? words : Array.Empty<string>();
            var untranslated = englishText
                .Where(pair => translated.TryGetValue(pair.Key, out var value) && value == pair.Value
                               && !allowed.Contains(pair.Value, StringComparer.Ordinal))
                .Select(pair => $"{pair.Key} = {pair.Value}")
                .ToList();
            Assert.True(untranslated.Count == 0,
                $"{slug} in {lang} still reads English on: {string.Join("; ", untranslated)}");
        }
    }

    private static JsonElement Hero(JsonElement page) =>
        page.GetProperty("sections").EnumerateArray().First(s => s.GetProperty("key").GetString() == "hero");

    private static Dictionary<string, string> CopyFields(JsonElement page)
    {
        var fields = new Dictionary<string, string>();
        var pageTitle = page.GetProperty("title").GetString();
        if (!string.IsNullOrWhiteSpace(pageTitle)) fields["page.title"] = pageTitle!;

        var index = 0;
        foreach (var section in page.GetProperty("sections").EnumerateArray())
        {
            var key = section.GetProperty("key").GetString()!;
            foreach (var name in new[] { "eyebrow", "title", "subtitle", "body", "actionLabel" })
            {
                if (!section.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String) continue;
                var text = value.GetString();
                if (!string.IsNullOrWhiteSpace(text)) fields[$"{index}:{key}.{name}"] = text!;
            }
            var item = 0;
            foreach (var entry in section.GetProperty("items").EnumerateArray())
            {
                foreach (var name in new[] { "title", "body", "label" })
                {
                    if (!entry.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String) continue;
                    var text = value.GetString();
                    if (!string.IsNullOrWhiteSpace(text)) fields[$"{index}:{key}.items[{item}].{name}"] = text!;
                }
                item++;
            }
            index++;
        }
        return fields;
    }
}
