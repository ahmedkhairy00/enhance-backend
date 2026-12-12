using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The console is three components, not a role. Every combination below is a separate person, because the whole
/// point of splitting it is that one can be granted without the others.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class PlatformConsoleTests
{
    private readonly ApiFactory _factory;

    public PlatformConsoleTests(ApiFactory factory) => _factory = factory;

    private async Task<string> PersonAsync(Api api, string email, string role)
    {
        var created = await api.PostAsync("/api/admin/users",
            new { email, fullName = "Console Person", password = ApiFactory.MemberPassword, role }, _factory.OperatorToken);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var login = await api.PostAsync("/api/auth/login", new { email, password = ApiFactory.MemberPassword });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        return (await login.BodyAsync()).GetProperty("token").GetString()!;
    }

    private async Task GrantAsync(Api api, string role, string component, bool visible)
    {
        var response = await api.PutAsync($"/api/admin/permissions/role/{role}/{component}", new { isVisible = visible }, _factory.OperatorToken);
        Assert.True(response.IsSuccessStatusCode, await response.TextAsync());
    }

    [Fact]
    public async Task The_permissions_answer_refuses_the_console_routes_the_console_itself_refuses()
    {
        using var api = new Api(_factory);
        var me = await api.GetAsync("/api/permissions/me", _factory.BetaAdminToken, ApiFactory.BetaSlug);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        var routes = (await me.BodyAsync()).GetProperty("routes").EnumerateArray()
            .Where(r => r.GetProperty("path").GetString() is "/api/platform/summary" or "/api/platform/workspaces")
            .ToList();
        Assert.NotEmpty(routes);
        Assert.All(routes, route =>
        {
            Assert.False(route.GetProperty("allowed").GetBoolean());
            Assert.Equal("component", route.GetProperty("because").GetString());
        });
    }

    [Fact]
    public async Task A_plain_tenant_admin_is_refused_the_whole_console()
    {
        using var api = new Api(_factory);
        var beta = _factory.BetaAdminToken;
        Assert.Equal(HttpStatusCode.Forbidden, (await api.GetAsync("/api/platform/summary", beta, ApiFactory.BetaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.GetAsync("/api/platform/workspaces", beta, ApiFactory.BetaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.PostAsync("/api/platform/workspaces",
            new { companyName = "Nope", fullName = "No Body", email = "nope@nope.local", password = "Pass-1234" }, beta, ApiFactory.BetaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.PatchAsync($"/api/platform/workspaces/{_factory.BetaTenantId}/active",
            new { isActive = false }, beta, ApiFactory.BetaSlug)).StatusCode);
    }

    [Fact]
    public async Task A_manager_granted_create_can_create_and_nothing_else()
    {
        using var api = new Api(_factory);
        var email = $"create-{Guid.NewGuid():N}@alpha.local";
        var person = await PersonAsync(api, email, "Manager");
        // granted to the role, so this Manager holds it and every other Manager does not need to
        await GrantAsync(api, "Manager", "platform.create", true);
        try
        {
            var created = await api.PostAsync("/api/platform/workspaces",
                new { companyName = "Made By Manager", fullName = "Made Owner", email = $"made-{Guid.NewGuid():N}@made.local", password = "Pass-1234" },
                person, ApiFactory.AlphaSlug);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await api.GetAsync("/api/platform/summary", person, ApiFactory.AlphaSlug)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await api.GetAsync("/api/platform/workspaces", person, ApiFactory.AlphaSlug)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await api.PatchAsync($"/api/platform/workspaces/{_factory.BetaTenantId}/active",
                new { isActive = false }, person, ApiFactory.AlphaSlug)).StatusCode);
        }
        finally
        {
            await GrantAsync(api, "Manager", "platform.create", false);
        }
    }

    [Fact]
    public async Task A_manager_granted_the_list_can_read_and_nothing_else()
    {
        using var api = new Api(_factory);
        var email = $"list-{Guid.NewGuid():N}@alpha.local";
        var person = await PersonAsync(api, email, "Manager");
        await GrantAsync(api, "Manager", "platform.workspaces", true);
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/platform/summary", person, ApiFactory.AlphaSlug)).StatusCode);
            var page = await api.GetAsync("/api/platform/workspaces", person, ApiFactory.AlphaSlug);
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            Assert.True((await page.BodyAsync()).GetProperty("total").GetInt32() >= 2);
            Assert.Equal(HttpStatusCode.Forbidden, (await api.PostAsync("/api/platform/workspaces",
                new { companyName = "No", fullName = "No", email = "no@no.local", password = "Pass-1234" }, person, ApiFactory.AlphaSlug)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await api.PatchAsync($"/api/platform/workspaces/{_factory.BetaTenantId}/active",
                new { isActive = false }, person, ApiFactory.AlphaSlug)).StatusCode);
        }
        finally
        {
            await GrantAsync(api, "Manager", "platform.workspaces", false);
        }
    }

    [Fact]
    public async Task A_manager_granted_deactivate_can_switch_one_off_and_nothing_else()
    {
        using var api = new Api(_factory);
        var email = $"off-{Guid.NewGuid():N}@alpha.local";
        var person = await PersonAsync(api, email, "Manager");
        await GrantAsync(api, "Manager", "platform.deactivate", true);
        try
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await api.GetAsync("/api/platform/summary", person, ApiFactory.AlphaSlug)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await api.GetAsync("/api/platform/workspaces", person, ApiFactory.AlphaSlug)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await api.PostAsync("/api/platform/workspaces",
                new { companyName = "No", fullName = "No", email = "no2@no.local", password = "Pass-1234" }, person, ApiFactory.AlphaSlug)).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await api.PatchAsync($"/api/platform/workspaces/{_factory.BetaTenantId}/active",
                new { isActive = false }, person, ApiFactory.AlphaSlug)).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await api.PatchAsync($"/api/platform/workspaces/{_factory.BetaTenantId}/active",
                new { isActive = true }, person, ApiFactory.AlphaSlug)).StatusCode);
        }
        finally
        {
            await GrantAsync(api, "Manager", "platform.deactivate", false);
            await api.PatchAsync($"/api/platform/workspaces/{_factory.BetaTenantId}/active", new { isActive = true }, _factory.OperatorToken);
        }
    }

    [Fact]
    public async Task A_person_granted_one_component_keeps_it_while_the_role_does_not()
    {
        using var api = new Api(_factory);
        var email = $"person-{Guid.NewGuid():N}@alpha.local";
        var person = await PersonAsync(api, email, "Manager");
        var me = await (await api.GetAsync("/api/auth/me", person)).BodyAsync();
        var id = me.GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.Forbidden, (await api.GetAsync("/api/platform/summary", person, ApiFactory.AlphaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.PutAsync($"/api/admin/permissions/user/{id}/platform.workspaces", new { isVisible = true }, _factory.OperatorToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/platform/summary", person, ApiFactory.AlphaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.PostAsync("/api/platform/workspaces",
            new { companyName = "No", fullName = "No", email = "no3@no.local", password = "Pass-1234" }, person, ApiFactory.AlphaSlug)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await api.DeleteAsync($"/api/admin/permissions/user/{id}/platform.workspaces", _factory.OperatorToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.GetAsync("/api/platform/summary", person, ApiFactory.AlphaSlug)).StatusCode);
    }

    [Fact]
    public async Task Only_someone_who_holds_a_console_permission_can_grant_it()
    {
        using var api = new Api(_factory);
        var refused = await api.PutAsync("/api/admin/permissions/role/Manager/platform.create", new { isVisible = true }, _factory.BetaAdminToken);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        var refusedModule = await api.PutAsync("/api/admin/permissions/role/Admin/module/platform", new { isVisible = true }, _factory.BetaAdminToken);
        Assert.Equal(HttpStatusCode.Forbidden, refusedModule.StatusCode);

        var betaCatalogue = await (await api.GetAsync("/api/admin/permissions/catalogue", _factory.BetaAdminToken, ApiFactory.BetaSlug)).BodyAsync();
        Assert.DoesNotContain("platform", betaCatalogue.GetProperty("modules").EnumerateArray().Select(m => m.GetProperty("key").GetString()));

        var operatorCatalogue = await (await api.GetAsync("/api/admin/permissions/catalogue", _factory.OperatorToken)).BodyAsync();
        Assert.Contains("platform", operatorCatalogue.GetProperty("modules").EnumerateArray().Select(m => m.GetProperty("key").GetString()));
    }

    [Fact]
    public async Task A_workspace_created_from_the_console_is_a_free_trial()
    {
        using var api = new Api(_factory);
        var created = await api.PostAsync("/api/platform/workspaces", new
        {
            companyName = "Console Trial Co", fullName = "Console Owner",
            email = $"console-{Guid.NewGuid():N}@console.local", password = "Pass-1234"
        }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var row = await created.BodyAsync();
        Assert.Equal("growth", row.GetProperty("planCode").GetString());
        Assert.True(row.GetProperty("isTrial").GetBoolean());
        var days = (row.GetProperty("trialEndsAt").GetDateTimeOffset() - DateTimeOffset.UtcNow).TotalDays;
        Assert.InRange(days, 13.9, 14.1);
    }
}
