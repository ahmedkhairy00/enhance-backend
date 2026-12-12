using System.Net;
using System.Text.Json;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Creating an account, and adding a development, are privileges an admin grants rather than properties of a role.
/// The reason is the one the owner gave: he is away and the work must not stop. An admin hands a manager those two
/// abilities, takes them back the same way, and the refusal is immediate. Above the grant sits the ceiling: a person
/// hands out only a role below his own, so no grant turns a manager into somebody who can mint an admin.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class AccountCreationGrantTests
{
    private readonly ApiFactory _factory;

    public AccountCreationGrantTests(ApiFactory factory) => _factory = factory;

    private sealed record Stage(Api Api, string OwnerToken, string ManagerToken, string Slug);

    /// A workspace of its own, so the seat and project limits of the shared one cannot decide the answer.
    private async Task<Stage> StageAsync()
    {
        var api = new Api(_factory);
        var email = $"grants-{Guid.NewGuid():N}@grants.local";
        var signup = await api.PostAsync("/api/auth/signup", new
        {
            companyName = "Grants Realty", fullName = "Grants Owner", email, password = ApiFactory.MemberPassword
        });
        Assert.True(signup.IsSuccessStatusCode, await signup.TextAsync());

        var ownerToken = (await (await api.PostAsync("/api/auth/login",
            new { email, password = ApiFactory.MemberPassword })).BodyAsync()).GetProperty("token").GetString()!;
        var me = await (await api.GetAsync("/api/auth/me", ownerToken)).BodyAsync();
        var slug = me.GetProperty("tenant").GetProperty("slug").GetString()!;

        var managerEmail = $"grants-manager-{Guid.NewGuid():N}@grants.local";
        var manager = await api.PostAsync("/api/admin/users", new
        {
            email = managerEmail, fullName = "Grants Manager", password = ApiFactory.MemberPassword, role = "Manager"
        }, ownerToken, slug);
        Assert.True(manager.IsSuccessStatusCode, await manager.TextAsync());

        var managerToken = (await (await api.PostAsync("/api/auth/login",
            new { email = managerEmail, password = ApiFactory.MemberPassword })).BodyAsync())
            .GetProperty("token").GetString()!;

        return new Stage(api, ownerToken, managerToken, slug);
    }

    private static async Task GrantAsync(Stage stage, string component, bool visible) =>
        Assert.True((await stage.Api.PutAsync($"/api/admin/permissions/role/Manager/{component}",
            new { isVisible = visible }, stage.OwnerToken, stage.Slug)).IsSuccessStatusCode,
            $"granting {component} failed");

    private static object Person(string role) => new
    {
        email = $"granted-{Guid.NewGuid():N}@grants.local", fullName = "Granted Person",
        password = ApiFactory.MemberPassword, role, jobTitle = "Broker"
    };

    private static string? CodeOf(JsonElement body, string field) =>
        body.TryGetProperty("errorCodes", out var codes) && codes.TryGetProperty(field, out var entry)
            ? entry.GetProperty("code").GetString()
            : null;

    [Fact]
    public async Task A_manager_with_the_grant_adds_a_broker_and_is_refused_a_manager()
    {
        var stage = await StageAsync();
        using var api = stage.Api;
        await GrantAsync(stage, "admin.users", true);
        await GrantAsync(stage, "admin.accounts.create", true);

        var broker = await api.PostAsync("/api/admin/users", Person("Sales"), stage.ManagerToken, stage.Slug);
        Assert.Equal(HttpStatusCode.Created, broker.StatusCode);

        // The ceiling: he hands out only what sits below his own, so a Manager or an Admin is refused. The Admin case
        // is caught by the older one-admin rule, which answers first; either way no grant can mint one.
        var anotherManager = await api.PostAsync("/api/admin/users", Person("Manager"), stage.ManagerToken, stage.Slug);
        Assert.Equal(HttpStatusCode.BadRequest, anotherManager.StatusCode);
        Assert.Equal("role.above_own", CodeOf(await anotherManager.BodyAsync(), "role"));

        var anAdmin = await api.PostAsync("/api/admin/users", Person("Admin"), stage.ManagerToken, stage.Slug);
        Assert.Equal(HttpStatusCode.BadRequest, anAdmin.StatusCode);
        Assert.Equal("role.admin_exists", CodeOf(await anAdmin.BodyAsync(), "role"));
    }

    [Fact]
    public async Task Revoking_the_grant_refuses_him_on_the_next_request()
    {
        var stage = await StageAsync();
        using var api = stage.Api;
        await GrantAsync(stage, "admin.users", true);
        await GrantAsync(stage, "admin.accounts.create", true);
        Assert.Equal(HttpStatusCode.Created,
            (await api.PostAsync("/api/admin/users", Person("Sales"), stage.ManagerToken, stage.Slug)).StatusCode);

        await GrantAsync(stage, "admin.accounts.create", false);

        // No cache to wait out: the very next request is refused.
        var refused = await api.PostAsync("/api/admin/users", Person("Sales"), stage.ManagerToken, stage.Slug);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }

    [Fact]
    public async Task A_manager_adds_a_project_only_while_the_grant_is_on()
    {
        var stage = await StageAsync();
        using var api = stage.Api;

        object Project() => new
        {
            name = $"Granted Project {Guid.NewGuid().ToString("N")[..6]}", city = "Cairo", district = "Maadi",
            isPublished = false
        };

        // Without the grant the catalogue answers him, but adding does not.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.PostAsync("/api/admin/projects", Project(), stage.ManagerToken, stage.Slug)).StatusCode);

        await GrantAsync(stage, "admin.projects.create", true);
        Assert.Equal(HttpStatusCode.Created,
            (await api.PostAsync("/api/admin/projects", Project(), stage.ManagerToken, stage.Slug)).StatusCode);

        await GrantAsync(stage, "admin.projects.create", false);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.PostAsync("/api/admin/projects", Project(), stage.ManagerToken, stage.Slug)).StatusCode);
    }
}
