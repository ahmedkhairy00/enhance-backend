using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// A salesperson reads the unit catalogue and still cannot change it.
///
/// <para>Reading and writing were one switch, admin.listings, held by Admin and Manager - so the New contract screen
/// had nothing to offer a Sales person's unit picker and refused at the guard instead. That refusal is a dead end
/// dressed as a safety measure: a salesperson who cannot see a unit cannot put one in a contract.</para>
///
/// <para>Both halves are asserted here, because the half that gets skipped is the second one. A permission change
/// that quietly widens a write is worse than the dead end it replaces, so the reads are proved to open and every
/// write is proved to stay shut for the same token.</para>
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ListingsReadPermissionTests
{
    private readonly ApiFactory _factory;

    public ListingsReadPermissionTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Sales_reads_the_catalogue()
    {
        using var api = new Api(_factory);

        var list = await api.GetAsync("/api/admin/properties", _factory.SalesToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var body = await list.BodyAsync();
        var items = body.TryGetProperty("items", out var wrapped) ? wrapped : body;
        Assert.NotEmpty(items.EnumerateArray());
        var unitId = items.EnumerateArray().First().GetProperty("id").GetGuid();

        // The detail as well as the list: the editor reads one unit in full, and a picker that opens a unit needs it.
        var detail = await api.GetAsync($"/api/admin/properties/{unitId}", _factory.SalesToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        Assert.Equal(unitId, (await detail.BodyAsync()).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Sales_still_cannot_write_the_catalogue()
    {
        using var api = new Api(_factory);

        var created = await api.PostAsync("/api/admin/properties", new
        {
            title = "A unit a salesperson must not create", description = "No", type = "villa", status = "available",
            price = 1_000_000m, currency = "EGP", bedrooms = 2, bathrooms = 1, areaSqm = 100.0, city = "Cairo",
            district = "Maadi", isPublished = false, isFeatured = false, features = Array.Empty<string>()
        }, _factory.SalesToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.Forbidden, created.StatusCode);

        var list = await api.GetAsync("/api/admin/properties", _factory.OperatorToken, ApiFactory.AlphaSlug);
        var items = (await list.BodyAsync()).GetProperty("items").EnumerateArray().ToList();
        var unitId = items.First().GetProperty("id").GetGuid();

        var updated = await api.PutAsync($"/api/admin/properties/{unitId}", new { title = "Renamed by a salesperson" },
            _factory.SalesToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.Forbidden, updated.StatusCode);

        var deleted = await api.DeleteAsync($"/api/admin/properties/{unitId}", _factory.SalesToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.Forbidden, deleted.StatusCode);
    }
}
