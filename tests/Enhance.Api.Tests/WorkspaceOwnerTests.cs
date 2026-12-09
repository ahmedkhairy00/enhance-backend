using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// One Admin per workspace, and that Admin is the owner: nobody inside the workspace can add a second one, switch
/// them off, demote them or take a component away from them, and only they can hand the workspace over.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class WorkspaceOwnerTests
{
    private readonly ApiFactory _factory;

    public WorkspaceOwnerTests(ApiFactory factory) => _factory = factory;

    /// <summary>A workspace of its own, so a handover here cannot disturb the workspace the other tests share.</summary>
    private async Task<(Api Api, string OwnerToken, Guid OwnerId, string ManagerToken, Guid ManagerId)> NewWorkspaceAsync()
    {
        var api = new Api(_factory);
        var email = $"owner-{Guid.NewGuid():N}@owner.local";
        var signup = await api.PostAsync("/api/auth/signup", new
        {
            companyName = "Owner Test Realty", fullName = "Workspace Owner", email, password = ApiFactory.MemberPassword
        });
        Assert.True(signup.IsSuccessStatusCode, await signup.TextAsync());
        var ownerToken = (await (await api.PostAsync("/api/auth/login", new { email, password = ApiFactory.MemberPassword })).BodyAsync())
            .GetProperty("token").GetString()!;
        var ownerId = (await (await api.GetAsync("/api/auth/me", ownerToken)).BodyAsync()).GetProperty("id").GetGuid();

        var managerEmail = $"manager-{Guid.NewGuid():N}@owner.local";
        var created = await api.PostAsync("/api/admin/users", new
        {
            email = managerEmail, fullName = "Workspace Manager", password = ApiFactory.MemberPassword, role = "Manager"
        }, ownerToken);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var managerId = (await created.BodyAsync()).GetProperty("id").GetGuid();
        var managerToken = (await (await api.PostAsync("/api/auth/login", new { email = managerEmail, password = ApiFactory.MemberPassword })).BodyAsync())
            .GetProperty("token").GetString()!;

        return (api, ownerToken, ownerId, managerToken, managerId);
    }

    [Fact]
    public async Task A_second_Admin_cannot_be_created()
    {
        var (api, ownerToken, _, _, _) = await NewWorkspaceAsync();
        using var _api = api;

        var refused = await api.PostAsync("/api/admin/users", new
        {
            email = $"second-admin-{Guid.NewGuid():N}@owner.local", fullName = "Second Admin",
            password = ApiFactory.MemberPassword, role = "Admin"
        }, ownerToken);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("one Admin", await refused.TextAsync());

        var users = await (await api.GetAsync("/api/admin/users?pageSize=100", ownerToken)).BodyAsync();
        var admins = users.GetProperty("items").EnumerateArray()
            .Count(u => u.GetProperty("roles").EnumerateArray().Any(r => r.GetString() == "Admin"));
        Assert.Equal(1, admins);
    }

    [Fact]
    public async Task The_owner_cannot_be_deactivated()
    {
        var (api, ownerToken, ownerId, _, _) = await NewWorkspaceAsync();
        using var _api = api;

        var refused = await api.PatchAsync($"/api/admin/users/{ownerId}/active", new { isActive = false }, ownerToken);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("owner", await refused.TextAsync(), StringComparison.OrdinalIgnoreCase);

        var still = await (await api.GetAsync("/api/auth/me", ownerToken)).BodyAsync();
        Assert.True(still.GetProperty("isActive").GetBoolean());
    }

    [Fact]
    public async Task A_component_cannot_be_switched_off_for_the_owner_or_for_their_role()
    {
        var (api, ownerToken, ownerId, _, _) = await NewWorkspaceAsync();
        using var _api = api;

        var byRole = await api.PutAsync("/api/admin/permissions/role/Admin/admin.reports", new { isVisible = false }, ownerToken);
        Assert.Equal(HttpStatusCode.BadRequest, byRole.StatusCode);
        Assert.Contains("owner", await byRole.TextAsync(), StringComparison.OrdinalIgnoreCase);

        var byPerson = await api.PutAsync($"/api/admin/permissions/user/{ownerId}/admin.reports", new { isVisible = false }, ownerToken);
        Assert.Equal(HttpStatusCode.BadRequest, byPerson.StatusCode);

        var byModule = await api.PutAsync("/api/admin/permissions/role/Admin/module/admin", new { isVisible = false }, ownerToken);
        Assert.Equal(HttpStatusCode.BadRequest, byModule.StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/admin/reports", ownerToken)).StatusCode);
    }

    [Fact]
    public async Task A_manager_cannot_touch_permissions_at_all()
    {
        var (api, ownerToken, _, managerToken, _) = await NewWorkspaceAsync();
        using var _api = api;

        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.PutAsync("/api/admin/permissions/role/Manager/admin.reports", new { isVisible = false }, managerToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.PutAsync("/api/admin/permissions/role/Editor/admin.reports", new { isVisible = false }, managerToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.GetAsync("/api/admin/permissions/catalogue", managerToken)).StatusCode);

        Assert.Equal(HttpStatusCode.OK,
            (await api.PutAsync("/api/admin/permissions/role/Editor/admin.reports", new { isVisible = false }, ownerToken)).StatusCode);
    }

    [Fact]
    public async Task There_is_no_way_inside_a_workspace_to_hand_over_or_demote_the_Admin()
    {
        var (api, ownerToken, ownerId, managerToken, managerId) = await NewWorkspaceAsync();
        using var _api = api;

        // The self-service handover is gone: the route does not exist for anybody.
        Assert.Equal(HttpStatusCode.NotFound,
            (await api.PostAsync("/api/admin/ownership/transfer", new { userId = managerId }, ownerToken)).StatusCode);

        // The owner cannot demote themselves: there is no role route to call, and the account stays the Admin.
        Assert.Equal(HttpStatusCode.NotFound,
            (await api.PutAsync($"/api/admin/users/{ownerId}/role", new { role = "Manager" }, ownerToken)).StatusCode);
        var me = await (await api.GetAsync("/api/auth/me", ownerToken)).BodyAsync();
        Assert.Contains("Admin", me.GetProperty("roles").EnumerateArray().Select(r => r.GetString()));

        // A manager cannot deactivate the owner either.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.PatchAsync($"/api/admin/users/{ownerId}/active", new { isActive = false }, managerToken)).StatusCode);
    }

    [Fact]
    public async Task The_platform_role_moves_the_Admin_of_a_workspace_and_nobody_else_can()
    {
        var (api, ownerToken, ownerId, managerToken, managerId) = await NewWorkspaceAsync();
        using var _api = api;
        var tenantId = (await (await api.GetAsync("/api/auth/me", ownerToken)).BodyAsync())
            .GetProperty("tenant").GetProperty("id").GetGuid();

        // A tenant Admin cannot reach the platform route at all.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.PutAsync($"/api/platform/workspaces/{tenantId}/admin", new { userId = managerId }, ownerToken)).StatusCode);
        // Neither can a manager, nor a plain signed-in person without the platform role.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.PutAsync($"/api/platform/workspaces/{tenantId}/admin", new { userId = managerId }, managerToken)).StatusCode);

        // The operator holds the platform role and moves the Admin, naming what the old one becomes.
        var moved = await api.PutAsync($"/api/platform/workspaces/{tenantId}/admin",
            new { userId = managerId, previousRole = "Sales" }, _factory.OperatorToken);
        Assert.True(moved.IsSuccessStatusCode, await moved.TextAsync());

        // A token carries the roles it was signed with, so the new Admin signs in again before the console opens.
        var managerEmail = (await (await api.GetAsync("/api/auth/me", managerToken)).BodyAsync()).GetProperty("email").GetString()!;
        var newAdminToken = (await (await api.PostAsync("/api/auth/login", new { email = managerEmail, password = ApiFactory.MemberPassword })).BodyAsync())
            .GetProperty("token").GetString()!;

        var users = await (await api.GetAsync("/api/admin/users?pageSize=100", newAdminToken)).BodyAsync();
        var admins = users.GetProperty("items").EnumerateArray()
            .Where(u => u.GetProperty("roles").EnumerateArray().Any(r => r.GetString() == "Admin"))
            .Select(u => u.GetProperty("id").GetGuid()).ToList();
        Assert.Single(admins);
        Assert.Equal(managerId, admins[0]);

        var previous = await (await api.GetAsync("/api/admin/users?pageSize=100", newAdminToken)).BodyAsync();
        var old = previous.GetProperty("items").EnumerateArray().First(u => u.GetProperty("id").GetGuid() == ownerId);
        Assert.Contains("Sales", old.GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
        Assert.DoesNotContain("Admin", old.GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
    }

    [Fact]
    public async Task The_platform_role_is_read_as_SuperAdmin()
    {
        using var api = new Api(_factory);
        var meta = await (await api.GetAsync("/api/meta/validation")).BodyAsync();
        var labels = meta.GetProperty("allowed").GetProperty("roleLabels").EnumerateArray()
            .ToDictionary(r => r.GetProperty("name").GetString()!, r => r.GetProperty("label").GetString());
        Assert.Equal("SuperAdmin", labels["PlatformOwner"]);
        Assert.Equal("Admin", labels["Admin"]);

        var me = await (await api.GetAsync("/api/auth/me", _factory.OperatorToken)).BodyAsync();
        var mine = me.GetProperty("roles").EnumerateArray().Select(r => r.GetString()).ToList();
        var myLabels = me.GetProperty("roleLabels").EnumerateArray().Select(r => r.GetString()).ToList();
        Assert.Contains("SuperAdmin", myLabels);
        Assert.Contains("PlatformOwner", mine);
    }
}
