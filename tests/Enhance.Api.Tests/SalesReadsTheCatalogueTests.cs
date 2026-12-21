using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// A broker reads the catalogue and does not write it. The reading half is what the contract editor needs: a broker
/// who may write a contract for a unit and may not read the unit list has a screen they cannot fill. The writing half
/// is where it always was, and this proves the widening did not move it.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class SalesReadsTheCatalogueTests
{
    private readonly ApiFactory _factory;

    public SalesReadsTheCatalogueTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task A_broker_reads_the_unit_list_and_the_unit_itself()
    {
        using var api = new Api(_factory);

        var list = await api.GetAsync("/api/admin/properties?pageSize=5", _factory.SalesToken, ApiFactory.AlphaSlug);
        Assert.True(list.StatusCode == HttpStatusCode.OK, await list.TextAsync());
        var body = await list.BodyAsync();
        var items = body.GetProperty("items");
        Assert.True(items.GetArrayLength() > 0, "The catalogue this workspace sells has units in it.");

        var id = items[0].GetProperty("id").GetGuid();
        var one = await api.GetAsync($"/api/admin/properties/{id}", _factory.SalesToken, ApiFactory.AlphaSlug);
        Assert.True(one.StatusCode == HttpStatusCode.OK, await one.TextAsync());
    }

    [Fact]
    public async Task A_broker_still_cannot_write_the_catalogue()
    {
        using var api = new Api(_factory);

        var create = await api.PostAsync("/api/admin/properties", new
        {
            title = "A unit a broker may not add", category = "apartment", city = "Cairo", district = "Maadi",
            areaSqm = 120
        }, _factory.SalesToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);

        var unit = (await (await api.GetAsync("/api/admin/properties?pageSize=1", _factory.SalesToken,
            ApiFactory.AlphaSlug)).BodyAsync()).GetProperty("items")[0].GetProperty("id").GetGuid();

        var edit = await api.PutAsync($"/api/admin/properties/{unit}", new
        {
            title = "Renamed by a broker", category = "apartment", city = "Cairo", district = "Maadi", areaSqm = 120
        }, _factory.SalesToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.Forbidden, edit.StatusCode);

        var remove = await api.DeleteAsync($"/api/admin/properties/{unit}", _factory.SalesToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.Forbidden, remove.StatusCode);
    }

    [Fact]
    public async Task An_editor_still_cannot_read_the_catalogue()
    {
        using var api = new Api(_factory);
        var list = await api.GetAsync("/api/admin/properties?pageSize=5", _factory.EditorToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
    }

    [Fact]
    public async Task The_manager_and_the_admin_read_it_as_they_did()
    {
        using var api = new Api(_factory);
        foreach (var token in new[] { _factory.ManagerToken, _factory.OperatorToken })
        {
            var list = await api.GetAsync("/api/admin/properties?pageSize=5", token, ApiFactory.AlphaSlug);
            Assert.True(list.StatusCode == HttpStatusCode.OK, await list.TextAsync());
        }
    }
}
