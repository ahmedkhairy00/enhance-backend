using System.Net;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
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

    /// <summary>
    /// The console's figures count across the whole platform, so they read through the per-workspace filter - and that
    /// also stopped them noticing that a workspace was removed. A person inside a deleted company was counted as a
    /// person the platform has. This seeds a workspace with one of everything, reads the summary, removes the
    /// workspace, and reads it again: the same rows have to stop being counted, while still existing in the database.
    /// </summary>
    [Fact]
    public async Task The_summary_stops_counting_what_lives_inside_a_removed_workspace()
    {
        using var api = new Api(_factory);
        var before = await SettledSummaryAsync(api);

        // A workspace and one row of every kind the summary counts, written directly so the test owns exactly what it
        // is measuring and does not depend on four other screens accepting a payload.
        var tag = Guid.NewGuid().ToString("N")[..8];
        var tenantId = Guid.NewGuid();
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Tenants.Add(new Tenant { Id = tenantId, Slug = $"counting-{tag}", Name = $"Counting {tag}", Plan = "standard", IsActive = true });
            db.Users.Add(new AppUser
            {
                Id = Guid.NewGuid(), TenantId = tenantId, UserName = $"person-{tag}@example.test",
                NormalizedUserName = $"PERSON-{tag}@EXAMPLE.TEST", Email = $"person-{tag}@example.test",
                NormalizedEmail = $"PERSON-{tag}@EXAMPLE.TEST", EmailConfirmed = true, SecurityStamp = Guid.NewGuid().ToString()
            });
            db.Properties.Add(new Property { TenantId = tenantId, Slug = $"counting-unit-{tag}", Title = "Counting unit" });
            db.Projects.Add(new Project { TenantId = tenantId, Slug = $"counting-project-{tag}", Name = "Counting project" });
            db.Leads.Add(new Lead { TenantId = tenantId, Name = "Counting lead", Email = $"lead-{tag}@example.test" });
            db.MediaAssets.Add(new MediaAsset { TenantId = tenantId, StorageKey = $"counting/{tag}.webp", SizeBytes = 50_000_000 });
            await db.SaveChangesAsync();
        }

        // While the workspace is live, every figure carries it.
        var live = await SettledSummaryAsync(api);
        Assert.Equal(before.Users + 1, live.Users);
        Assert.Equal(before.Properties + 1, live.Properties);
        Assert.Equal(before.Projects + 1, live.Projects);
        Assert.Equal(before.Leads + 1, live.Leads);
        Assert.True(live.StorageBytes >= before.StorageBytes + 50_000_000);

        var removed = await api.DeleteAsync($"/api/platform/workspaces/{tenantId}", _factory.OperatorToken);
        Assert.True(removed.IsSuccessStatusCode, await removed.TextAsync());

        // Removed: the rows are still in the database, and none of them is work the platform is carrying any more.
        var after = await SettledSummaryAsync(api);
        // The counts come back exactly. Storage is measured as "at least my fifty megabytes are gone", because the
        // API keeps seeding its own content in the background and those bytes are not this test's business.
        Assert.True(before.Users == after.Users && before.Properties == after.Properties && before.Projects == after.Projects
                    && before.Leads == after.Leads && after.StorageBytes <= live.StorageBytes - 50_000_000,
            $"users before={before.Users} live={live.Users} after={after.Users} | props before={before.Properties} live={live.Properties} after={after.Properties} | projects before={before.Projects} live={live.Projects} after={after.Projects} | leads before={before.Leads} live={live.Leads} after={after.Leads} | bytes before={before.StorageBytes} live={live.StorageBytes} after={after.StorageBytes}");

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.True(await db.Users.IgnoreQueryFilters().AnyAsync(u => u.TenantId == tenantId));
            Assert.True(await db.Properties.IgnoreQueryFilters().AnyAsync(p => p.TenantId == tenantId));
            Assert.True(await db.Leads.IgnoreQueryFilters().AnyAsync(l => l.TenantId == tenantId));
        }
    }

    /// <summary>
    /// The summary once it has stopped moving. The API seeds its own content after it starts serving, so the first
    /// reads after start-up can grow under a test; two consecutive equal readings mean the platform's numbers are
    /// settled and a delta measured across them means what it says.
    /// </summary>
    private async Task<(int Users, int Properties, int Projects, int Leads, long StorageBytes)> SettledSummaryAsync(Api api)
    {
        // Settled means settled for the figures this test measures, and the slowest of them is storage: the platform
        // keeps writing its own media for a while after it starts serving, in bursts. Two equal readings 150ms apart
        // can both land inside one pause, so the baseline is only accepted after the whole tuple has held still for
        // several readings in a row.
        var previous = await SummaryAsync(api);
        var steady = 0;
        for (var attempt = 0; attempt < 60; attempt++)
        {
            await Task.Delay(200);
            var next = await SummaryAsync(api);
            if (next.Equals(previous))
            {
                if (++steady >= 5) return next;
            }
            else
            {
                steady = 0;
            }
            previous = next;
        }
        return previous;
    }

    private async Task<(int Users, int Properties, int Projects, int Leads, long StorageBytes)> SummaryAsync(Api api)
    {
        var response = await api.GetAsync("/api/platform/summary", _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.BodyAsync();
        return (body.GetProperty("users").GetInt32(), body.GetProperty("properties").GetInt32(),
            body.GetProperty("projects").GetInt32(), body.GetProperty("leads").GetInt32(),
            body.GetProperty("storageBytes").GetInt64());
    }
}
