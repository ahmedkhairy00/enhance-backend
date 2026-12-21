using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Listings are their own component: a Manager can be given the listings without the rest of the admin module, and
/// until the grant is there the API refuses the routes rather than only hiding the screen.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ListingsPermissionTests
{
    private readonly ApiFactory _factory;

    public ListingsPermissionTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task A_manager_holds_the_catalogue_and_a_broker_reads_it_without_writing_it()
    {
        using var api = new Api(_factory);

        // The catalogue is what a manager runs, so it is his by default now rather than only after a grant.
        foreach (var path in new[] { "/api/admin/properties", "/api/admin/projects", "/api/admin/developers" })
            Assert.Equal(HttpStatusCode.OK, (await api.GetAsync(path, _factory.ManagerToken, ApiFactory.AlphaSlug)).StatusCode);

        // A broker reads the catalogue and does not write it. This used to say the catalogue was not his at all, and
        // the reason it changed is the contract editor: a broker writes contracts for units, so a broker who cannot
        // read the unit list has a screen they cannot fill. Reading is its own component, admin.listings.read, held by
        // Admin, Manager and Sales; writing stayed behind the Manager policy.
        Assert.Equal(HttpStatusCode.OK,
            (await api.GetAsync("/api/admin/properties", _factory.SalesToken, ApiFactory.AlphaSlug)).StatusCode);
        // The projects list is a different question and did not move: it is still the manager's.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.GetAsync("/api/admin/projects", _factory.SalesToken, ApiFactory.AlphaSlug)).StatusCode);
        // Reading is all it is: the write routes still refuse a broker at the policy, before any component is read.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.PostAsync("/api/admin/properties", new { title = "A unit a broker may not add" },
                _factory.SalesToken, ApiFactory.AlphaSlug)).StatusCode);

        // People stay the admin's: that route asks for the Admin role before any component is consulted, so a
        // manager is refused whatever his switches say.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.GetAsync("/api/admin/users", _factory.ManagerToken, ApiFactory.AlphaSlug)).StatusCode);
    }

    [Fact]
    public async Task The_admin_holds_listings_without_a_grant_and_the_public_site_is_unchanged()
    {
        using var api = new Api(_factory);

        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/admin/properties", _factory.OperatorToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/admin/projects", _factory.OperatorToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/admin/developers", _factory.OperatorToken)).StatusCode);

        // What a visitor gets is untouched by the console switch.
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/properties")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/developers")).StatusCode);

        // The component is on the route, so /api/permissions/me reports the same answer the guard enforces.
        var me = await (await api.GetAsync("/api/permissions/me", _factory.OperatorToken)).BodyAsync();
        Assert.Contains("admin.listings", me.GetRawText());
    }
}
