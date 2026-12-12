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
    public async Task A_manager_holds_no_listings_until_the_grant_is_given()
    {
        using var api = new Api(_factory);

        foreach (var path in new[] { "/api/admin/properties", "/api/admin/projects", "/api/admin/developers" })
        {
            var refused = await api.GetAsync(path, _factory.ManagerToken, ApiFactory.AlphaSlug);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Contains("admin.listings", await refused.TextAsync());
        }

        var grant = await api.PutAsync("/api/admin/permissions/role/Manager/admin.listings",
            new { isVisible = true }, _factory.OperatorToken);
        Assert.True(grant.IsSuccessStatusCode, await grant.TextAsync());
        try
        {
            foreach (var path in new[] { "/api/admin/properties", "/api/admin/projects", "/api/admin/developers" })
                Assert.Equal(HttpStatusCode.OK, (await api.GetAsync(path, _factory.ManagerToken, ApiFactory.AlphaSlug)).StatusCode);

            // The grant is for listings only: a manager cannot grant himself the next component, which is the
            // difference between holding a permission and being able to hand permissions out.
            Assert.Equal(HttpStatusCode.Forbidden,
                (await api.PutAsync("/api/admin/permissions/role/Manager/admin.users",
                    new { isVisible = true }, _factory.ManagerToken)).StatusCode);
        }
        finally
        {
            await api.DeleteAsync("/api/admin/permissions/role/Manager/admin.listings", _factory.OperatorToken);
        }

        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.GetAsync("/api/admin/properties", _factory.ManagerToken, ApiFactory.AlphaSlug)).StatusCode);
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
