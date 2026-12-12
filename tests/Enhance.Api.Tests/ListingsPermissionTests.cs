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
    public async Task A_manager_holds_the_catalogue_and_a_broker_does_not()
    {
        using var api = new Api(_factory);

        // The catalogue is what a manager runs, so it is his by default now rather than only after a grant.
        foreach (var path in new[] { "/api/admin/properties", "/api/admin/projects", "/api/admin/developers" })
            Assert.Equal(HttpStatusCode.OK, (await api.GetAsync(path, _factory.ManagerToken, ApiFactory.AlphaSlug)).StatusCode);

        // A broker writes enquiries and shows flats; the catalogue is not his. The route's own policy refuses him
        // before any component is consulted, so the refusal carries no component sentence.
        foreach (var path in new[] { "/api/admin/properties", "/api/admin/projects" })
            Assert.Equal(HttpStatusCode.Forbidden,
                (await api.GetAsync(path, _factory.SalesToken, ApiFactory.AlphaSlug)).StatusCode);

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
