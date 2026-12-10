using System.Net;
using System.Text.Json;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The slider on the platform's own front page: the operator writes it through the console, the page reads it without
/// a token, and nobody else can change it. A page nobody has written slides for keeps its own built-in slider, so
/// adding this control never blanks a live page.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class PlatformHeroTests
{
    private readonly ApiFactory _factory;

    public PlatformHeroTests(ApiFactory factory) => _factory = factory;

    private static object Slide(string image, string title, string body = "", string actionLabel = "", string actionUrl = "",
        Dictionary<string, object>? translations = null) => new
    {
        imageUrl = image, title, body, actionLabel, actionUrl,
        translations = translations ?? new Dictionary<string, object>()
    };

    private static async Task<JsonElement> PublicAsync(Api api, string? lang = null) =>
        await (await api.GetAsync("/api/content/platform/hero" + (lang is null ? "" : $"?lang={lang}"), null,
            ApiFactory.AlphaSlug)).BodyAsync();

    [Fact]
    public async Task The_operator_writes_the_slides_and_the_page_reads_them_in_order()
    {
        using var api = new Api(_factory);

        var save = await api.PutAsync("/api/platform/hero", new
        {
            intervalSeconds = 6,
            slides = new[]
            {
                Slide("assets/images/hero-1.jpg", "One desk", "Every listing, every enquiry, one place.",
                    "Start a trial", "/signup",
                    new Dictionary<string, object>
                    {
                        ["ar"] = new { title = "مكتب واحد", body = "كل وحدة وكل استفسار في مكان واحد.", actionLabel = "ابدأ تجربة" }
                    }),
                Slide("/assets/images/hero-2.jpg", "Every enquiry answered", "By the person who owns the unit.",
                    "See the desk", "#desk"),
                Slide("https://cdn.example.test/hero-3.jpg", "One price", "No seats and no modules.",
                    "See the price", "#pricing")
            }
        }, _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.True(save.IsSuccessStatusCode, await save.TextAsync());

        var page = await PublicAsync(api);
        Assert.True(page.GetProperty("isConfigured").GetBoolean());
        Assert.Equal(6, page.GetProperty("intervalSeconds").GetInt32());

        var slides = page.GetProperty("slides").EnumerateArray().ToList();
        Assert.Equal(3, slides.Count);
        Assert.Equal(new[] { "One desk", "Every enquiry answered", "One price" },
            slides.Select(s => s.GetProperty("title").GetString()));
        Assert.Equal(new[] { 1, 2, 3 }, slides.Select(s => s.GetProperty("sortOrder").GetInt32()));
        Assert.Equal("#desk", slides[1].GetProperty("actionUrl").GetString());
        Assert.Equal("assets/images/hero-1.jpg", slides[0].GetProperty("imageUrl").GetString());

        // A slide translated in Arabic reads in Arabic; the two that are not fall back to the page's own language
        // rather than going blank, which is what the editor promises when it says an empty field shows the text above.
        var arabic = await PublicAsync(api, "ar");
        var arabicSlides = arabic.GetProperty("slides").EnumerateArray().ToList();
        Assert.Equal("مكتب واحد", arabicSlides[0].GetProperty("title").GetString());
        Assert.Equal("ابدأ تجربة", arabicSlides[0].GetProperty("actionLabel").GetString());
        Assert.Equal("Every enquiry answered", arabicSlides[1].GetProperty("title").GetString());

        // The screen's read carries every language a slide has, and the languages the page runs.
        var admin = await (await api.GetAsync("/api/platform/hero", _factory.OperatorToken, ApiFactory.AlphaSlug)).BodyAsync();
        Assert.True(admin.GetProperty("isConfigured").GetBoolean());
        var first = admin.GetProperty("slides").EnumerateArray().First();
        Assert.Equal("مكتب واحد",
            first.GetProperty("translations").GetProperty("ar").GetProperty("title").GetString());
        Assert.Contains("ar", admin.GetProperty("languages").EnumerateArray().Select(l => l.GetString()));
        Assert.False(string.IsNullOrWhiteSpace(admin.GetProperty("defaultLanguage").GetString()));

        // Replacing the set: one slide, the rest gone, and a gone slide takes its translations with it.
        var replace = await api.PutAsync("/api/platform/hero", new
        {
            intervalSeconds = 9,
            slides = new[] { Slide("assets/images/hero-1.jpg", "Only slide") }
        }, _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.True(replace.IsSuccessStatusCode, await replace.TextAsync());

        var replaced = await PublicAsync(api);
        Assert.Equal(1, replaced.GetProperty("slides").GetArrayLength());
        Assert.Equal(9, replaced.GetProperty("intervalSeconds").GetInt32());
        var replacedArabic = await PublicAsync(api, "ar");
        Assert.Equal("Only slide", replacedArabic.GetProperty("slides")[0].GetProperty("title").GetString());

        // Clearing it is a real state: the page falls back to its own slider instead of rendering nothing.
        var clear = await api.PutAsync("/api/platform/hero",
            new { intervalSeconds = 7, slides = Array.Empty<object>() }, _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.True(clear.IsSuccessStatusCode, await clear.TextAsync());
        var cleared = await PublicAsync(api);
        Assert.False(cleared.GetProperty("isConfigured").GetBoolean());
        Assert.Equal(0, cleared.GetProperty("slides").GetArrayLength());
    }

    [Theory]
    [InlineData("manager")]
    [InlineData("sales")]
    [InlineData("editor")]
    public async Task Only_the_operator_changes_the_slides(string who)
    {
        using var api = new Api(_factory);
        var token = who switch
        {
            "manager" => _factory.ManagerToken,
            "sales" => _factory.SalesToken,
            _ => _factory.EditorToken
        };

        var request = new { intervalSeconds = 7, slides = new[] { Slide("assets/images/hero-1.jpg", "Taken over") } };

        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.PutAsync("/api/platform/hero", request, token, ApiFactory.AlphaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.GetAsync("/api/platform/hero", token, ApiFactory.AlphaSlug)).StatusCode);

        // The page itself stays public: refusing the write does not close the read.
        Assert.Equal(HttpStatusCode.OK,
            (await api.GetAsync("/api/content/platform/hero", null, ApiFactory.AlphaSlug)).StatusCode);
    }

    [Fact]
    public async Task The_write_and_its_read_refuse_a_caller_with_no_token()
    {
        using var api = new Api(_factory);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await api.GetAsync("/api/platform/hero", null, ApiFactory.AlphaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await api.PutAsync("/api/platform/hero", new { intervalSeconds = 7, slides = Array.Empty<object>() },
                null, ApiFactory.AlphaSlug)).StatusCode);
    }

    [Fact]
    public async Task A_bad_slider_is_refused_before_anything_is_written()
    {
        using var api = new Api(_factory);

        async Task Refused(object body, string because)
        {
            var response = await api.PutAsync("/api/platform/hero", body, _factory.OperatorToken, ApiFactory.AlphaSlug);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest,
                $"{because} answered {(int)response.StatusCode}: {await response.TextAsync()}");
        }

        await Refused(new { intervalSeconds = 1, slides = Array.Empty<object>() }, "an interval of one second");
        await Refused(new { intervalSeconds = 21, slides = Array.Empty<object>() }, "an interval of twenty-one seconds");
        await Refused(new
        {
            intervalSeconds = 7,
            slides = Enumerable.Range(0, 9).Select(i => Slide($"assets/images/hero-{i}.jpg", $"Slide {i}")).ToArray()
        }, "nine slides");
        await Refused(new { intervalSeconds = 7, slides = new[] { Slide("", "No picture") } }, "a slide with no image");
        await Refused(new { intervalSeconds = 7, slides = new[] { Slide("javascript:alert(1)", "Bad scheme") } },
            "an image that is not a path or a link");
        await Refused(new { intervalSeconds = 7, slides = new[] { Slide("assets/images/hero-1.jpg", "  ") } },
            "a slide with no headline");
        await Refused(new
        {
            intervalSeconds = 7,
            slides = new[] { Slide("assets/images/hero-1.jpg", "No destination", actionLabel: "Press me") }
        }, "a button with no link");
        await Refused(new
        {
            intervalSeconds = 7,
            slides = new[]
            {
                Slide("assets/images/hero-1.jpg", "Unknown language",
                    translations: new Dictionary<string, object> { ["xx"] = new { title = "Nope" } })
            }
        }, "a translation into a language the site does not run");

        // Nothing above landed: the page still reads whatever was there before, and a good request still works.
        var good = await api.PutAsync("/api/platform/hero", new
        {
            intervalSeconds = 7,
            slides = new[] { Slide("assets/images/hero-1.jpg", "Still the operator's to write") }
        }, _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.True(good.IsSuccessStatusCode, await good.TextAsync());

        var page = await PublicAsync(api);
        Assert.Equal("Still the operator's to write", page.GetProperty("slides")[0].GetProperty("title").GetString());

        // Leave the page as the rest of the suite expects to find it: no slides of ours.
        Assert.True((await api.PutAsync("/api/platform/hero", new { intervalSeconds = 7, slides = Array.Empty<object>() },
            _factory.OperatorToken, ApiFactory.AlphaSlug)).IsSuccessStatusCode);
    }
}
