using System.Net;
using System.Text.Json;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The seeded catalogue is the platform's own demonstration of a brokerage. It must not name a development, a
/// developer or a brokerage that somebody else owns: a demo workspace carrying a real compound's name reads as that
/// company's stock the day a stranger opens the site. These are the names it used to carry.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class CatalogueNamingTests
{
    private readonly ApiFactory _factory;

    public CatalogueNamingTests(ApiFactory factory) => _factory = factory;

    private static readonly string[] OtherPeoplesBrands =
    {
        "Palm Hills", "Mivida", "Hyde Park", "Hacienda", "Waterway", "Zayed Regency",
        "Sodic", "Mountain View", "Emaar", "Orascom", "Tatweer", "Misr Italia"
    };

    [Fact]
    public async Task The_seeded_catalogue_names_no_real_development()
    {
        using var api = new Api(_factory);
        var response = await api.GetAsync("/api/properties?pageSize=100", slug: ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.BodyAsync();

        var items = body.TryGetProperty("items", out var paged) ? paged : body;
        Assert.Equal(JsonValueKind.Array, items.ValueKind);
        Assert.True(items.GetArrayLength() > 0, "the seeded catalogue is empty, so this proves nothing");

        var offending = new List<string>();
        foreach (var item in items.EnumerateArray())
        {
            var text = string.Join(" | ", new[] { "title", "district", "city", "description" }
                .Where(name => item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
                .Select(name => item.GetProperty(name).GetString()));
            foreach (var brand in OtherPeoplesBrands)
                if (text.Contains(brand, StringComparison.OrdinalIgnoreCase)) offending.Add($"{brand}: {text}");
        }

        Assert.True(offending.Count == 0, "the seed still names somebody else's development: " + string.Join("; ", offending));
    }
}
