using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>A unit's category is stored in one spelling, filtered on exactly, and refused when it is not one of the ten.</summary>
[Collection(ApiCollection.Name)]
public sealed class PropertyCategoryTests
{
    private readonly ApiFactory _factory;

    public PropertyCategoryTests(ApiFactory factory) => _factory = factory;

    private static object Unit(string title, string? category) => new
    {
        title, description = "A unit for the category test", price = 2_400_000m, bedrooms = 3, bathrooms = 2,
        areaSqm = 150.0, city = "Cairo", district = "New Cairo", status = "available", isPublished = true,
        isFeatured = false, category
    };

    [Fact]
    public async Task A_category_is_stored_in_the_one_spelling_the_filter_uses()
    {
        using var api = new Api(_factory);
        var title = $"Garden Flat {Guid.NewGuid():N}";

        var created = await api.PostAsync("/api/admin/properties", Unit(title, "Ground Floor with Garden"),
            _factory.OperatorToken);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var id = (await created.BodyAsync()).GetProperty("id").GetGuid();

        var detail = await (await api.GetAsync($"/api/admin/properties/{id}", _factory.OperatorToken)).BodyAsync();
        Assert.Equal("ground-floor-with-garden", detail.GetProperty("category").GetString());

        var admin = await (await api.GetAsync("/api/admin/properties?category=ground-floor-with-garden",
            _factory.OperatorToken)).BodyAsync();
        var titles = admin.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("title").GetString()).ToList();
        Assert.Contains(title, titles);

        var other = await (await api.GetAsync("/api/admin/properties?category=villa",
            _factory.OperatorToken)).BodyAsync();
        Assert.DoesNotContain(title, other.GetProperty("items").EnumerateArray()
            .Select(r => r.GetProperty("title").GetString()));

        // The public list filters on the same stored value.
        var published = await (await api.GetAsync(
            $"/api/properties?category=ground-floor-with-garden&q={Uri.EscapeDataString(title)}")).BodyAsync();
        Assert.Contains(title, published.GetProperty("items").EnumerateArray()
            .Select(r => r.GetProperty("title").GetString()));
    }

    [Fact]
    public async Task A_category_outside_the_ten_is_refused_and_an_absent_one_is_left_empty()
    {
        using var api = new Api(_factory);

        var bad = await api.PostAsync("/api/admin/properties", Unit($"Bad Category {Guid.NewGuid():N}", "castle"),
            _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("ground-floor-with-garden", await bad.TextAsync());

        var badFilter = await api.GetAsync("/api/admin/properties?category=castle", _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.BadRequest, badFilter.StatusCode);

        var plain = await api.PostAsync("/api/admin/properties", Unit($"No Category {Guid.NewGuid():N}", null),
            _factory.OperatorToken);
        Assert.True(plain.IsSuccessStatusCode, await plain.TextAsync());
        var id = (await plain.BodyAsync()).GetProperty("id").GetGuid();
        var detail = await (await api.GetAsync($"/api/admin/properties/{id}", _factory.OperatorToken)).BodyAsync();
        Assert.False(detail.TryGetProperty("category", out var category) && category.ValueKind != System.Text.Json.JsonValueKind.Null);
    }

    [Fact]
    public async Task Every_one_of_the_ten_categories_is_accepted()
    {
        using var api = new Api(_factory);
        var all = new[]
        {
            "apartment", "villa", "townhouse", "duplex", "penthouse", "ground-floor-with-garden", "chalet",
            "administrative-office", "commercial", "land"
        };

        foreach (var category in all)
        {
            var created = await api.PostAsync("/api/admin/properties", Unit($"Cat {category} {Guid.NewGuid():N}", category),
                _factory.OperatorToken);
            Assert.True(created.IsSuccessStatusCode, $"{category}: {await created.TextAsync()}");
        }
    }
}
