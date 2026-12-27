using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Step 10's first half, at the API: a workspace made from the public page, its owner seeing only its own rows, and
/// each role it adds landing on its own screens. The one-time password link and the seat cap are covered elsewhere
/// (OwnerAuthTests, and the seat cap in SendAndSpendSideEffectTests), so this class is about the walk itself.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class NewWorkspaceWalkTests
{
    private readonly ApiFactory _factory;

    public NewWorkspaceWalkTests(ApiFactory factory) => _factory = factory;

    private async Task<(Api Api, string OwnerToken, Guid TenantId, string Slug)> SignUpAsync(string label)
    {
        var api = new Api(_factory);
        var email = $"{label}-{Guid.NewGuid():N}@newworkspace.local";
        var signup = await api.PostAsync("/api/auth/signup", new
        {
            companyName = $"Walk Realty {label}",
            fullName = "Walk Owner",
            email,
            password = ApiFactory.MemberPassword
        });
        Assert.True(signup.IsSuccessStatusCode, await signup.TextAsync());
        var slug = (await signup.BodyAsync()).GetProperty("tenantSlug").GetString()!;
        var signIn = await api.PostAsync("/api/auth/login", new { email, password = ApiFactory.MemberPassword });
        Assert.True(signIn.IsSuccessStatusCode, await signIn.TextAsync());
        var token = (await signIn.BodyAsync()).GetProperty("token").GetString()!;
        var me = await (await api.GetAsync("/api/auth/me", token)).BodyAsync();
        return (api, token, me.GetProperty("tenant").GetProperty("id").GetGuid(), slug);
    }

    [Fact]
    public async Task A_workspace_from_the_public_page_sees_only_its_own_rows()
    {
        var (api, ownerToken, tenantId, slug) = await SignUpAsync("solo");
        using var _ = api;

        var properties = await api.GetAsync("/api/admin/properties?pageSize=1", ownerToken, slug);
        Assert.True(properties.IsSuccessStatusCode, await properties.TextAsync());
        // A workspace from nothing starts with nothing of somebody else's: its catalogue is its own.
        Assert.Equal(0, (await properties.BodyAsync()).GetProperty("total").GetInt32());

        // A row that exists in another workspace is not there, by id.
        var resources = await _factory.ResourcesAsync();
        var foreign = await api.GetAsync($"/api/admin/properties/{resources.AlphaPropertyId}", ownerToken, slug);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);

        // And the same for a lead and a project, so it is the boundary rather than one handler.
        Assert.Equal(HttpStatusCode.NotFound,
            (await api.GetAsync($"/api/admin/leads/{resources.AlphaLeadId}", ownerToken, slug)).StatusCode);
        // Projects have no read-by-id route, so the boundary is proved on the list instead: the other workspace's
        // project is not in this workspace's list.
        var projects = await (await api.GetAsync("/api/admin/projects?pageSize=100", ownerToken, slug)).BodyAsync();
        var items = projects.ValueKind == System.Text.Json.JsonValueKind.Array
            ? projects
            : projects.GetProperty("items");
        Assert.DoesNotContain(items.EnumerateArray(),
            project => project.GetProperty("id").GetGuid() == resources.AlphaProjectId);

        // The workspace is its own: the id the owner signed in with is the workspace it was made in.
        Assert.NotEqual(_factory.AlphaTenantId, tenantId);
    }

    [Fact]
    public async Task Each_role_the_workspace_adds_lands_on_its_own_screens()
    {
        var (api, ownerToken, _, slug) = await SignUpAsync("roles");
        using var _ = api;

        async Task<(string Email, string Token, Guid Id)> AddAsync(string role)
        {
            var email = $"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@newworkspace.local";
            var created = await api.PostAsync("/api/admin/users", new
            {
                email, fullName = $"{role} Person", password = ApiFactory.MemberPassword, role
            }, ownerToken, slug);
            Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
            var id = (await created.BodyAsync()).GetProperty("id").GetGuid();
            var signIn = await api.PostAsync("/api/auth/login", new { email, password = ApiFactory.MemberPassword });
            Assert.True(signIn.IsSuccessStatusCode, await signIn.TextAsync());
            return (email, (await signIn.BodyAsync()).GetProperty("token").GetString()!, id);
        }

        var manager = await AddAsync("Manager");
        var sales = await AddAsync("Sales");
        var editor = await AddAsync("Editor");

        // What each of them may reach, from the product's own map rather than from a guess.
        async Task<HashSet<string>> AllowedAsync(string token)
        {
            var me = await (await api.GetAsync("/api/permissions/me", token, slug)).BodyAsync();
            return me.GetProperty("routes").EnumerateArray()
                .Where(route => route.GetProperty("allowed").GetBoolean())
                .Select(route => $"{route.GetProperty("method").GetString()} {route.GetProperty("path").GetString()}")
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        var managerRoutes = await AllowedAsync(manager.Token);
        var salesRoutes = await AllowedAsync(sales.Token);
        var editorRoutes = await AllowedAsync(editor.Token);

        // The editor holds the narrowest set: no people, no enquiries, and none of the site's admin routes, which the
        // route manifest puts in the Manager class.
        Assert.DoesNotContain("POST /api/admin/users", editorRoutes);
        Assert.DoesNotContain("GET /api/admin/leads", editorRoutes);
        Assert.DoesNotContain(editorRoutes, route => route.Contains("/api/admin/content/", StringComparison.OrdinalIgnoreCase));
        Assert.NotEmpty(editorRoutes);

        // The broker works enquiries and campaigns, and does not run the workspace or hand out accounts.
        Assert.Contains("GET /api/admin/leads", salesRoutes);
        Assert.DoesNotContain("POST /api/admin/users", salesRoutes);

        // The manager runs the workspace's work and the site's own content, and still cannot hand out accounts, which
        // is the admin's alone.
        Assert.Contains("GET /api/admin/leads", managerRoutes);
        Assert.Contains(managerRoutes, route => route.Contains("/api/admin/content/", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("POST /api/admin/users", managerRoutes);

        // The owner holds the account screen; nobody else does.
        var ownerRoutes = await AllowedAsync(ownerToken);
        Assert.Contains("POST /api/admin/users", ownerRoutes);

        // And the refusal is real, not just a map: the editor is refused the account screen by the route itself.
        var refused = await api.GetAsync("/api/admin/users", editor.Token, slug);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }
}
