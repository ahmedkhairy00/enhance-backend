using System.Net;
using System.Text.Json;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// A brand new workspace renders a composed front page that lives only in the front, so its home page holds no
/// sections. The first hero save used to give that page exactly one section and the front stopped composing, which
/// is the defect these tests hold shut: the hero save may now carry the composed page and write it, but only into a
/// page that has nothing in it, and only once.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class HeroSeedSectionsTests
{
    private readonly ApiFactory _factory;

    public HeroSeedSectionsTests(ApiFactory factory) => _factory = factory;

    /// <summary>A workspace made the way the console makes one: two pages, no sections, nothing composed in the database.</summary>
    private async Task<(string Slug, string OwnerToken)> NewWorkspaceAsync(Api api)
    {
        var email = $"hero-{Guid.NewGuid():N}@hero.local";
        var created = await api.PostAsync("/api/platform/workspaces", new
        {
            companyName = $"Hero Seed {Guid.NewGuid():N}",
            fullName = "Hero Owner",
            email,
            password = ApiFactory.MemberPassword
        }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var row = await created.BodyAsync();

        var login = await api.PostAsync("/api/auth/login", new { email, password = ApiFactory.MemberPassword });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        return (row.GetProperty("slug").GetString()!, (await login.BodyAsync()).GetProperty("token").GetString()!);
    }

    /// <summary>The four sections a composed home page renders, in the shape the public page hands the front.</summary>
    private static object[] Composed() =>
    [
        new
        {
            key = "hero", kind = "Hero", eyebrow = "Composed", title = "Sent by the front", subtitle = "Composed subline",
            actionLabel = "Browse", actionUrl = "/properties", imageUrl = "/assets/images/hero-1.jpg"
        },
        new
        {
            key = "featured", kind = "FeaturedProperties", eyebrow = "Featured", title = "Homes to see", subtitle = "A short list",
            actionLabel = "All properties", actionUrl = "/properties"
        },
        new
        {
            key = "numbers", kind = "Stats", title = "By the numbers",
            items = new object[]
            {
                new { title = "Properties", value = "48" },
                new { title = "Advisors", value = "6" }
            }
        },
        new
        {
            key = "close", kind = "Cta", title = "Tell us what you are looking for", actionLabel = "Talk to us", actionUrl = "/#contact"
        }
    ];

    /// <summary>
    /// A hero save. A null <paramref name="seedSections"/> leaves the field out entirely, which is the shape the front
    /// sent before this existed; an empty array sends it and holds nothing.
    /// </summary>
    private static Dictionary<string, object?> HeroBody(object[]? seedSections)
    {
        var body = new Dictionary<string, object?>
        {
            ["headline"] = "A place to start",
            ["subline"] = "The first save",
            ["primaryLabel"] = "Browse",
            ["primaryUrl"] = "/properties",
            ["slides"] = new object[] { new { imageUrl = "/assets/images/hero-1.jpg", caption = "One" } }
        };
        if (seedSections is not null) body["seedSections"] = seedSections;
        return body;
    }

    private async Task<JsonElement> PublicHomeAsync(Api api, string slug)
    {
        var response = await api.GetAsync("/api/content/pages/home", tenantHeader: slug);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.BodyAsync();
    }

    private static List<string> Keys(JsonElement page) =>
        page.GetProperty("sections").EnumerateArray().Select(s => s.GetProperty("key").GetString()!).ToList();

    [Fact]
    public async Task An_empty_page_takes_the_composed_sections_and_the_public_site_renders_them()
    {
        using var api = new Api(_factory);
        var (slug, owner) = await NewWorkspaceAsync(api);

        // Before the save the page really is empty: the composed four exist only in the front.
        Assert.Empty(Keys(await PublicHomeAsync(api, slug)));

        var saved = await api.PutAsync("/api/admin/content/hero", HeroBody(Composed()), owner, slug);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(3, (await saved.BodyAsync()).GetProperty("seeded").GetInt32());

        var page = await PublicHomeAsync(api, slug);
        // The hero this request wrote, plus the three composed sections it carried: nothing lost, nothing doubled.
        Assert.Equal(4, Keys(page).Count);
        Assert.Equal(["hero", "featured", "numbers", "close"], Keys(page));

        var featured = page.GetProperty("sections").EnumerateArray().First(s => s.GetProperty("key").GetString() == "featured");
        Assert.Equal("Homes to see", featured.GetProperty("title").GetString());
        Assert.Equal("/properties", featured.GetProperty("actionUrl").GetString());
        var numbers = page.GetProperty("sections").EnumerateArray().First(s => s.GetProperty("key").GetString() == "numbers");
        Assert.Equal(2, numbers.GetProperty("items").GetArrayLength());
        // The hero is this request's own: its words come from the hero body, not from the composed copy of it.
        var hero = page.GetProperty("sections").EnumerateArray().First(s => s.GetProperty("key").GetString() == "hero");
        Assert.Equal("A place to start", hero.GetProperty("title").GetString());
    }

    [Fact]
    public async Task A_second_save_finds_sections_and_writes_nothing()
    {
        using var api = new Api(_factory);
        var (slug, owner) = await NewWorkspaceAsync(api);

        Assert.Equal(HttpStatusCode.OK, (await api.PutAsync("/api/admin/content/hero", HeroBody(Composed()), owner, slug)).StatusCode);
        Assert.Equal(4, Keys(await PublicHomeAsync(api, slug)).Count);

        var again = await api.PutAsync("/api/admin/content/hero", HeroBody(Composed()), owner, slug);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(0, (await again.BodyAsync()).GetProperty("seeded").GetInt32());
        Assert.Equal(4, Keys(await PublicHomeAsync(api, slug)).Count);
    }

    [Fact]
    public async Task A_page_with_its_own_sections_is_untouched_even_when_the_array_is_present()
    {
        using var api = new Api(_factory);
        var (slug, owner) = await NewWorkspaceAsync(api);

        // The page gets its sections on the first save, and a later save carries a different composed page: the page
        // it already has is what counts, so the new array is ignored rather than merged or replaced.
        Assert.Equal(HttpStatusCode.OK, (await api.PutAsync("/api/admin/content/hero", HeroBody(Composed()), owner, slug)).StatusCode);
        var before = Keys(await PublicHomeAsync(api, slug));
        Assert.Equal(4, before.Count);

        var other = new object[]
        {
            new { key = "replacement", kind = "Testimonials", title = "Should never appear" },
            new { key = "second", kind = "RichText", title = "Neither should this" }
        };
        var saved = await api.PutAsync("/api/admin/content/hero", HeroBody(other), owner, slug);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(0, (await saved.BodyAsync()).GetProperty("seeded").GetInt32());

        var after = Keys(await PublicHomeAsync(api, slug));
        Assert.Equal(before, after);
        Assert.DoesNotContain("replacement", after);
        Assert.DoesNotContain("second", after);
    }

    [Fact]
    public async Task An_empty_or_absent_array_behaves_as_before()
    {
        using var api = new Api(_factory);

        var (emptySlug, emptyOwner) = await NewWorkspaceAsync(api);
        var withEmpty = await api.PutAsync("/api/admin/content/hero", HeroBody([]), emptyOwner, emptySlug);
        Assert.Equal(HttpStatusCode.OK, withEmpty.StatusCode);
        Assert.Equal(0, (await withEmpty.BodyAsync()).GetProperty("seeded").GetInt32());
        Assert.Equal(["hero"], Keys(await PublicHomeAsync(api, emptySlug)));

        var (absentSlug, absentOwner) = await NewWorkspaceAsync(api);
        var withAbsent = await api.PutAsync("/api/admin/content/hero", HeroBody(null), absentOwner, absentSlug);
        Assert.Equal(HttpStatusCode.OK, withAbsent.StatusCode);
        Assert.Equal(0, (await withAbsent.BodyAsync()).GetProperty("seeded").GetInt32());
        Assert.Equal(["hero"], Keys(await PublicHomeAsync(api, absentSlug)));
    }

    [Fact]
    public async Task A_bad_section_is_refused_and_the_page_is_left_empty()
    {
        using var api = new Api(_factory);
        var (slug, owner) = await NewWorkspaceAsync(api);

        var bad = new object[]
        {
            new { key = "featured", kind = "NotASectionKind", title = "Should never be written" }
        };
        var refused = await api.PutAsync("/api/admin/content/hero", HeroBody(bad), owner, slug);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("kind", await refused.TextAsync(), StringComparison.OrdinalIgnoreCase);

        // Nothing was half applied: the page is still empty, so the next good save can still compose it.
        Assert.Empty(Keys(await PublicHomeAsync(api, slug)));
        Assert.Equal(HttpStatusCode.OK, (await api.PutAsync("/api/admin/content/hero", HeroBody(Composed()), owner, slug)).StatusCode);
        Assert.Equal(4, Keys(await PublicHomeAsync(api, slug)).Count);
    }
}
