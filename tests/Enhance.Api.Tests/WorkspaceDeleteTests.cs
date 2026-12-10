using System.Net;
using System.Text.Json;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Removing a workspace is a mark on its row, not a delete of what is inside it. These tests hold the whole of that
/// contract: the workspace stops serving its public site, its own people stop signing in, a token they already hold
/// stops working, the console lists it as deleted rather than losing it, and the operator's own workspace is refused.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class WorkspaceDeleteTests
{
    private readonly ApiFactory _factory;

    public WorkspaceDeleteTests(ApiFactory factory) => _factory = factory;

    /// <summary>A workspace made the way the console makes one, so nothing here is hand written into the database.</summary>
    private async Task<(Guid Id, string Slug, string Email)> CreateAsync(Api api)
    {
        var email = $"delete-{Guid.NewGuid():N}@delete.local";
        var created = await api.PostAsync("/api/platform/workspaces", new
        {
            companyName = $"Delete Test {Guid.NewGuid():N}",
            fullName = "Delete Owner",
            email,
            password = ApiFactory.MemberPassword
        }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var row = await created.BodyAsync();
        return (row.GetProperty("id").GetGuid(), row.GetProperty("slug").GetString()!, email);
    }

    private async Task<JsonElement> ListAsync(Api api, string? status)
    {
        var path = status is null ? "/api/platform/workspaces" : $"/api/platform/workspaces?status={status}";
        var response = await api.GetAsync(path, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.BodyAsync();
    }

    private static bool HasSlug(JsonElement page, string slug) =>
        page.GetProperty("items").EnumerateArray().Any(i => i.GetProperty("slug").GetString() == slug);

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
    public async Task A_deleted_workspace_stops_serving_and_its_people_stop_working()
    {
        using var api = new Api(_factory);
        var (id, slug, email) = await CreateAsync(api);

        // It is a working workspace before the removal: its public site answers, and its owner can sign in.
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/properties", tenantHeader: slug)).StatusCode);
        var login = await api.PostAsync("/api/auth/login", new { email, password = ApiFactory.MemberPassword });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var ownerToken = (await login.BodyAsync()).GetProperty("token").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/auth/me", ownerToken)).StatusCode);

        var deleted = await api.DeleteAsync($"/api/platform/workspaces/{id}", _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        // The public site is gone: the slug resolves to nothing, so the caller is told there is no such workspace.
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync("/api/properties", tenantHeader: slug)).StatusCode);
        // Signing in is refused, with the reason a person can read.
        var refusedLogin = await api.PostAsync("/api/auth/login", new { email, password = ApiFactory.MemberPassword });
        Assert.Equal(HttpStatusCode.Forbidden, refusedLogin.StatusCode);
        Assert.Contains("deleted", (await refusedLogin.TextAsync()), StringComparison.OrdinalIgnoreCase);
        // A token signed before the removal is refused too, on the very next request.
        Assert.Equal(HttpStatusCode.Forbidden, (await api.GetAsync("/api/auth/me", ownerToken)).StatusCode);
        // And its admin screens are unreachable.
        Assert.Equal(HttpStatusCode.Forbidden, (await api.GetAsync("/api/admin/properties", ownerToken, slug)).StatusCode);
    }

    [Fact]
    public async Task A_deleted_workspace_is_listed_as_deleted_rather_than_lost()
    {
        using var api = new Api(_factory);
        var (id, slug, _) = await CreateAsync(api);
        Assert.True(HasSlug(await ListAsync(api, null), slug));

        Assert.Equal(HttpStatusCode.NoContent, (await api.DeleteAsync($"/api/platform/workspaces/{id}", _factory.OperatorToken)).StatusCode);

        // Out of the ordinary list, in the deleted one, and the row says when and by whom.
        Assert.False(HasSlug(await ListAsync(api, null), slug));
        Assert.False(HasSlug(await ListAsync(api, "active"), slug));
        Assert.False(HasSlug(await ListAsync(api, "inactive"), slug));
        var deleted = await ListAsync(api, "deleted");
        Assert.True(HasSlug(deleted, slug));
        var row = deleted.GetProperty("items").EnumerateArray().First(i => i.GetProperty("slug").GetString() == slug);
        Assert.NotEqual(JsonValueKind.Null, row.GetProperty("deletedAt").ValueKind);
        var operatorId = (await (await api.GetAsync("/api/auth/me", _factory.OperatorToken)).BodyAsync()).GetProperty("id").GetGuid();
        Assert.Equal(operatorId, row.GetProperty("deletedByUserId").GetGuid());

        // Removing it twice is the same workspace in the same state, not an error.
        Assert.Equal(HttpStatusCode.NoContent, (await api.DeleteAsync($"/api/platform/workspaces/{id}", _factory.OperatorToken)).StatusCode);
    }

    [Fact]
    public async Task The_operators_own_workspace_cannot_be_deleted()
    {
        using var api = new Api(_factory);
        var refused = await api.DeleteAsync($"/api/platform/workspaces/{_factory.AlphaTenantId}", _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        // Nothing happened to it: the session still works and the public site still answers.
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/auth/me", _factory.OperatorToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/properties", tenantHeader: ApiFactory.AlphaSlug)).StatusCode);
    }

    [Fact]
    public async Task A_workspace_admin_cannot_delete_a_workspace()
    {
        using var api = new Api(_factory);
        var refused = await api.DeleteAsync($"/api/platform/workspaces/{_factory.BetaTenantId}", _factory.BetaAdminToken, ApiFactory.BetaSlug);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.PostAsync($"/api/platform/workspaces/{_factory.BetaTenantId}/restore", null, _factory.BetaAdminToken, ApiFactory.BetaSlug)).StatusCode);

        // The refusal is real: the workspace it named is untouched and still serving.
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/properties", tenantHeader: ApiFactory.BetaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/auth/me", _factory.BetaAdminToken)).StatusCode);
    }

    [Fact]
    public async Task A_restored_workspace_comes_back_switched_off_and_can_be_switched_on()
    {
        using var api = new Api(_factory);
        var (id, slug, email) = await CreateAsync(api);
        Assert.Equal(HttpStatusCode.NoContent, (await api.DeleteAsync($"/api/platform/workspaces/{id}", _factory.OperatorToken)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await api.PostAsync($"/api/platform/workspaces/{id}/restore", null, _factory.OperatorToken)).StatusCode);

        // The row is back and marked as not deleted, but it is not serving: switching it on stays a separate decision.
        var inactive = await ListAsync(api, "inactive");
        Assert.True(HasSlug(inactive, slug));
        var row = inactive.GetProperty("items").EnumerateArray().First(i => i.GetProperty("slug").GetString() == slug);
        // The API drops null fields, so a restored row simply has no deletedAt rather than a null one.
        Assert.False(row.TryGetProperty("deletedAt", out var deletedAt) && deletedAt.ValueKind != JsonValueKind.Null);
        Assert.False(row.GetProperty("isActive").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync("/api/properties", tenantHeader: slug)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.PostAsync("/api/auth/login", new { email, password = ApiFactory.MemberPassword })).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent,
            (await api.PatchAsync($"/api/platform/workspaces/{id}/active", new { isActive = true }, _factory.OperatorToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/properties", tenantHeader: slug)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.PostAsync("/api/auth/login", new { email, password = ApiFactory.MemberPassword })).StatusCode);
    }

    [Fact]
    public async Task Reading_the_platform_does_not_grant_removing_a_workspace()
    {
        using var api = new Api(_factory);
        var person = await PersonAsync(api, $"read-{Guid.NewGuid():N}@alpha.local", "Manager");
        await GrantAsync(api, "Manager", "platform.workspaces", true);
        try
        {
            var (id, slug, _) = await CreateAsync(api);

            Assert.Equal(HttpStatusCode.Forbidden,
                (await api.DeleteAsync($"/api/platform/workspaces/{id}", person, ApiFactory.AlphaSlug)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden,
                (await api.PostAsync($"/api/platform/workspaces/{id}/restore", null, person, ApiFactory.AlphaSlug)).StatusCode);

            // The read grant is intact and the refusal was real: the list still opens and the workspace still serves.
            Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/platform/workspaces", person, ApiFactory.AlphaSlug)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/properties", tenantHeader: slug)).StatusCode);
        }
        finally
        {
            await GrantAsync(api, "Manager", "platform.workspaces", false);
        }
    }

    [Fact]
    public async Task Removing_is_its_own_grant_and_does_not_carry_the_list()
    {
        using var api = new Api(_factory);
        var person = await PersonAsync(api, $"remover-{Guid.NewGuid():N}@alpha.local", "Manager");
        var (id, slug, _) = await CreateAsync(api);

        await GrantAsync(api, "Manager", "platform.delete", true);
        try
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await api.GetAsync("/api/platform/workspaces", person, ApiFactory.AlphaSlug)).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent,
                (await api.DeleteAsync($"/api/platform/workspaces/{id}", person, ApiFactory.AlphaSlug)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync("/api/properties", tenantHeader: slug)).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent,
                (await api.PostAsync($"/api/platform/workspaces/{id}/restore", null, person, ApiFactory.AlphaSlug)).StatusCode);
        }
        finally
        {
            await GrantAsync(api, "Manager", "platform.delete", false);
        }
    }
}
