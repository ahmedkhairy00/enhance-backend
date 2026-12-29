using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Identity;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The route that creates the first platform owner, and the four things it must never do: work when an owner already
/// exists, work on a wrong key, say which of those two it refused for, or exist at all on a deployment that never
/// configured a key.
///
/// Every test states its own precondition, because the role it adds and removes belongs to the class's one
/// application instance.
/// </summary>
public sealed class FirstOwnerSetupTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _api;

    public FirstOwnerSetupTests(ApiFactory api) => _api = api;

    private sealed record Owner(string Email, string Password);

    private static Owner NewOwner(string name) => new($"{name}@platform.local", "First-Owner-Pass1");

    /// <summary>
    /// Takes the platform role off every account, so the platform has no owner at all. Every account, not just the
    /// seeded one: a test that created an owner leaves it holding the role, and a precondition that only looked at the
    /// seed would then be false while reading as true, which makes the next test fail for the previous test's reason.
    /// </summary>
    private async Task NoOwnerAsync()
    {
        using var scope = _api.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        foreach (var holder in await users.GetUsersInRoleAsync("PlatformOwner"))
            await users.RemoveFromRoleAsync(holder, "PlatformOwner");
    }

    /// <summary>
    /// Puts the seeded owner back, so a test that needs one can rely on it. Both roles, because one test removes the
    /// role rows themselves and takes the seed's own Admin grant with them.
    /// </summary>
    private async Task WithOwnerAsync()
    {
        using var scope = _api.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var seeded = await users.FindByEmailAsync(ApiFactory.AdminEmail);
        if (seeded is null) return;
        foreach (var role in new[] { "Admin", "PlatformOwner" })
        {
            if (!await users.IsInRoleAsync(seeded, role))
                await users.AddToRoleAsync(seeded, role);
        }
    }

    private static async Task<HttpResponseMessage> SetupAsync(HttpClient client, Owner owner, string? key) =>
        await client.PostAsJsonAsync("/api/setup/first-owner", new { email = owner.Email, password = owner.Password, key });

    private static async Task<HttpStatusCode> LoginAsync(HttpClient client, Owner owner) =>
        (await client.PostAsJsonAsync("/api/auth/login", new { email = owner.Email, password = owner.Password })).StatusCode;

    [Fact]
    public async Task A_platform_that_already_has_an_owner_refuses_even_with_the_right_key()
    {
        await WithOwnerAsync();
        using var client = _api.Client();
        var owner = NewOwner("refused");

        var response = await SetupAsync(client, owner, ApiFactory.FirstOwnerKey);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginAsync(client, owner));
    }

    /// <summary>
    /// What the property really is: an outsider cannot tell from the response whether this deployment already has a
    /// platform owner. The bodies are compared with the trace identifier taken out, because AddProblemDetails stamps a
    /// fresh one on every response and it is not part of the answer. Do not "fix" this back to a byte comparison: two
    /// identical bodies are not something any HTTP response can produce while that stamp is there.
    /// </summary>
    [Fact]
    public async Task An_outsider_cannot_tell_a_wrong_key_from_a_platform_that_already_has_an_owner()
    {
        await WithOwnerAsync();
        using var client = _api.Client();

        var wrongKey = await SetupAsync(client, NewOwner("wrongkey"), "not-the-key");
        var ownerExists = await SetupAsync(client, NewOwner("wrongkey"), ApiFactory.FirstOwnerKey);

        Assert.Equal(HttpStatusCode.Forbidden, wrongKey.StatusCode);
        Assert.Equal(wrongKey.StatusCode, ownerExists.StatusCode);
        Assert.Equal(await AnswerAsync(wrongKey), await AnswerAsync(ownerExists));
    }

    /// <summary>The response as a caller can read it, minus the per-response trace identifier.</summary>
    private static async Task<string> AnswerAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var fields = document.RootElement.EnumerateObject()
            .Where(property => !string.Equals(property.Name, "traceId", StringComparison.OrdinalIgnoreCase))
            .OrderBy(property => property.Name, StringComparer.Ordinal)
            .Select(property => $"{property.Name}={property.Value.GetRawText()}");
        return string.Join("\n", fields);
    }

    [Fact]
    public async Task With_no_owner_the_right_key_creates_one_who_can_sign_in_and_open_the_console()
    {
        await NoOwnerAsync();
        using var client = _api.Client();
        var owner = NewOwner("firstowner");

        var response = await SetupAsync(client, owner, ApiFactory.FirstOwnerKey);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        // The point of the route: the account signs in through the ordinary login, and the platform answers it.
        Assert.Equal(HttpStatusCode.OK, await LoginAsync(client, owner));

        var token = await ApiFactory.TokenAsync(client, owner.Email, owner.Password);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/platform/summary");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        var summary = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, summary.StatusCode);

        // The console's own gate, and the one the front end actually asks: the permission component, not the role.
        // The account holds Admin as well as PlatformOwner, and an Admin is answered by ComponentResolver's Admin
        // branch before any grant row is read - so this is the assertion that the branch still lets the operator in.
        using var permissionsRequest = new HttpRequestMessage(HttpMethod.Get, "/api/permissions/me");
        permissionsRequest.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        var permissions = await client.SendAsync(permissionsRequest);
        Assert.Equal(HttpStatusCode.OK, permissions.StatusCode);
        using var document = JsonDocument.Parse(await permissions.Content.ReadAsStringAsync());
        var console = document.RootElement.GetProperty("components").EnumerateArray()
            .Single(c => c.GetProperty("key").GetString() == "platform.workspaces");
        Assert.True(console.GetProperty("visible").GetBoolean(),
            "a platform owner who is also the workspace's Admin must still open the console");

        await WithOwnerAsync();
    }

    /// <summary>
    /// The shape, stated as three facts about the rows it leaves behind: the operator is a user of the platform's own
    /// workspace, he is that workspace's Admin as well as the platform owner, and no workspace was made for him.
    ///
    /// All three matter for the same reason. The console's front page screen reads and writes the content of the
    /// workspace the request is bound to, and the platform's own page lives in the workspace Tenancy:DefaultSlug names
    /// (see PlatformPageEnsure). An operator in a workspace of his own would open that screen on an empty page and save
    /// into it while the public page stayed untouched, and a workspace created only to hold him would be listed and
    /// counted by the console as a company.
    /// </summary>
    [Fact]
    public async Task The_first_owner_is_an_admin_inside_the_platform_workspace_and_no_workspace_is_created()
    {
        await NoOwnerAsync();
        using var client = _api.Client();
        var owner = NewOwner("inplace");

        int workspacesBefore;
        Guid platformWorkspaceId;
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            workspacesBefore = await db.Tenants.IgnoreQueryFilters().CountAsync();
            platformWorkspaceId = await db.Tenants.IgnoreQueryFilters()
                .Where(t => t.Slug == ApiFactory.AlphaSlug).Select(t => t.Id).SingleAsync();
        }

        var response = await SetupAsync(client, owner, ApiFactory.FirstOwnerKey);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();

            // No workspace of his own, and nothing named after the shape this route used to build.
            Assert.Equal(workspacesBefore, await db.Tenants.IgnoreQueryFilters().CountAsync());
            Assert.DoesNotContain("platform-owner",
                await db.Tenants.IgnoreQueryFilters().Select(t => t.Slug).ToListAsync());

            var account = await db.Users.IgnoreQueryFilters().SingleAsync(u => u.Email == owner.Email);
            Assert.Equal(platformWorkspaceId, account.TenantId);
            Assert.True(await users.IsInRoleAsync(account, "Admin"));
            Assert.True(await users.IsInRoleAsync(account, "PlatformOwner"));
        }

        await WithOwnerAsync();
    }

    /// <summary>
    /// A database that has never been seeded has neither role row, and that is the case this route was first reported
    /// failing: the role creation was awaited with its result dropped, the grant that followed failed, and an account
    /// was left behind holding nothing while the platform counted no owner. Both rows are removed here, so the route
    /// has to create them itself before it can grant anything, and the account has to come out holding both.
    /// </summary>
    [Fact]
    public async Task With_the_role_rows_absent_it_creates_them_and_grants_both()
    {
        await NoOwnerAsync();

        // The roles themselves, and the grants that pointed at them. This is what an unseeded database looks like.
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var names = new[] { "PlatformOwner", "Admin" };
            var ids = await db.Roles.Where(r => names.Contains(r.Name)).Select(r => r.Id).ToListAsync();
            db.UserRoles.RemoveRange(db.UserRoles.Where(ur => ids.Contains(ur.RoleId)));
            db.Roles.RemoveRange(db.Roles.Where(r => ids.Contains(r.Id)));
            await db.SaveChangesAsync();
        }

        using var client = _api.Client();
        var owner = NewOwner("norole");

        var response = await SetupAsync(client, owner, ApiFactory.FirstOwnerKey);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();

            Assert.Equal(2, await db.Roles.CountAsync(r => r.Name == "PlatformOwner" || r.Name == "Admin"));

            var account = await db.Users.IgnoreQueryFilters().SingleAsync(u => u.Email == owner.Email);
            Assert.True(await users.IsInRoleAsync(account, "PlatformOwner"));
            Assert.True(await users.IsInRoleAsync(account, "Admin"));
        }

        // And the grant is real: the console's own route answers him.
        var token = await ApiFactory.TokenAsync(client, owner.Email, owner.Password);
        using (var request = new HttpRequestMessage(HttpMethod.Get, "/api/platform/summary"))
        {
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            var summary = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, summary.StatusCode);
        }

        await WithOwnerAsync();
    }

    /// <summary>
    /// A deployment whose Tenancy:DefaultSlug names a workspace that is not there is a deployment that has not been
    /// set up, and the answer says which slug it looked for instead of inventing a workspace to put the owner in.
    /// </summary>
    [Fact]
    public async Task With_no_workspace_at_the_configured_slug_it_refuses_and_names_the_slug()
    {
        using var api = _api.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Tenancy:DefaultSlug"] = "absent-workspace"
            })));
        // The host is started before the role is taken off, because starting it runs the seeder, and the seeder grants
        // PlatformOwner to the account Seed:AdminEmail names. Clearing first would leave the refusal coming from the
        // owner check instead of the one this test is about.
        using var client = api.CreateClient();
        await NoOwnerAsync();
        var owner = NewOwner("noslug");

        var response = await SetupAsync(client, owner, ApiFactory.FirstOwnerKey);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("absent-workspace", await DetailAsync(response));
        // Nothing was created: the account the request named cannot sign in.
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginAsync(client, owner));
        await WithOwnerAsync();
    }

    /// <summary>The problem detail, which is the sentence an operator reads in the panel.</summary>
    private static async Task<string> DetailAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.TryGetProperty("detail", out var detail) ? detail.GetString() ?? string.Empty : string.Empty;
    }

    [Fact]
    public async Task With_no_owner_a_wrong_key_creates_nothing()
    {
        await NoOwnerAsync();
        using var client = _api.Client();
        var owner = NewOwner("nobody");

        var response = await SetupAsync(client, owner, "not-the-key");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginAsync(client, owner));
        await WithOwnerAsync();
    }

    [Fact]
    public async Task The_route_does_not_exist_when_no_key_is_configured()
    {
        // A host of its own with the key emptied: the route is not mapped at all, so the answer is the router's 404
        // rather than a refusal from the handler.
        using var api = _api.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?> { ["Setup:FirstOwnerKey"] = "" })));
        using var client = api.CreateClient();

        var response = await SetupAsync(client, NewOwner("absent"), string.Empty);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
