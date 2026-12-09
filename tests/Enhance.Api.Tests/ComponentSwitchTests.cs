using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>A component switched off is refused by the API, not only hidden on the screen.</summary>
[Collection(ApiCollection.Name)]
public sealed class ComponentSwitchTests
{
    private readonly ApiFactory _factory;

    public ComponentSwitchTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Switching_reports_off_for_a_manager_makes_the_api_refuse_it()
    {
        using var api = new Api(_factory);
        var email = $"rep-{Guid.NewGuid():N}@alpha.local";
        var created = await api.PostAsync("/api/admin/users",
            new { email, fullName = "Report Manager", password = ApiFactory.MemberPassword, role = "Manager" }, _factory.OperatorToken);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var token = (await (await api.PostAsync("/api/auth/login", new { email, password = ApiFactory.MemberPassword })).BodyAsync())
            .GetProperty("token").GetString()!;

        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/admin/reports", token, ApiFactory.AlphaSlug)).StatusCode);

        var off = await api.PutAsync("/api/admin/permissions/role/Manager/admin.reports", new { isVisible = false }, _factory.OperatorToken);
        Assert.True(off.IsSuccessStatusCode, await off.TextAsync());
        try
        {
            var refused = await api.GetAsync("/api/admin/reports", token, ApiFactory.AlphaSlug);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Contains("admin.reports", await refused.TextAsync());
            Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/admin/overview", token, ApiFactory.AlphaSlug)).StatusCode);
        }
        finally
        {
            await api.DeleteAsync("/api/admin/permissions/role/Manager/admin.reports", _factory.OperatorToken);
        }
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/admin/reports", token, ApiFactory.AlphaSlug)).StatusCode);
    }

    [Fact]
    public async Task The_permission_screen_cannot_be_switched_off_for_admin()
    {
        using var api = new Api(_factory);
        var response = await api.PutAsync("/api/admin/permissions/role/Admin/admin.permissions", new { isVisible = false }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/admin/permissions/catalogue", _factory.OperatorToken)).StatusCode);
    }
}
