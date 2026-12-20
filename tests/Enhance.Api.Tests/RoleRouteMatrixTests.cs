using System.Net;
using System.Text.Json;
using Enhance.Api.Domain;
using Enhance.Api.Features.Permissions;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Every role against every route, not a sample of either.
///
/// The expectation comes from the manifest's own auth class and the policy it names, so the matrix is a
/// comparison between what the API says a route is and what it does when each role calls it. A refused route
/// must answer 401 or 403 to a role the class excludes; a route the class includes must never answer either.
/// Anything else - a 404, a 400, a 429 - is the route being reached, which is what an allowed caller gets.
///
/// The routes are called with the manifest's own sample addresses, so no row is created and nothing is deleted.
/// </summary>
[Collection(RoleRouteCollection.Name)]
public sealed class RoleRouteMatrixTests
{
    private readonly ApiFactory _factory;
    private readonly ITestOutputHelper _output;

    public RoleRouteMatrixTests(ApiFactory factory, ITestOutputHelper output)
    {
        _factory = factory;
        _output = output;
    }

    /// <summary>Who is calling, and the roles the policies would see for them.</summary>
    private sealed record Actor(string Name, string? Token, string[] Roles, bool IsPlatform, bool IsOwner);

    private async Task<Actor[]> ActorsAsync() => new[]
    {
        new Actor("anonymous", null, Array.Empty<string>(), false, false),
        new Actor("customer", _factory.CustomerToken, new[] { "Customer" }, false, false),
        new Actor("editor", _factory.EditorToken, new[] { "Editor" }, false, false),
        new Actor("sales", _factory.SalesToken, new[] { "Sales" }, false, false),
        new Actor("manager", _factory.ManagerToken, new[] { "Manager" }, false, false),
        // The seeded operator is also this workspace's admin, so it cannot separate Platform from Admin: that is
        // why the two actors below exist.
        new Actor("admin", _factory.AlphaAdminToken, new[] { "Admin" }, true, false),
        // A platform operator who is nothing else: PlatformOwner and no workspace role.
        new Actor("platform-operator", await PlatformOperatorTokenAsync(), new[] { ComponentRegistry.OperatorRole }, true, false),
        // A workspace admin who is not an operator. It cannot be the alpha owner: a workspace has exactly one Admin,
        // its owner, and the invite route refuses a second with role.admin_exists - correct behaviour, and the reason
        // this actor is the beta workspace's owner instead. Its refusals below are over-determined (class and tenant
        // both refuse it), so the load-bearing claim is the map: a non-operator's map allows no platform route.
        new Actor("workspace-admin", _factory.BetaAdminToken, new[] { "Admin" }, false, false)
    };

    private string? _operatorToken;

    /// <summary>
    /// The separation the fixture cannot give: a person holding PlatformOwner and nothing else. Neither product route
    /// can make one - /api/setup/first-owner refuses once any owner exists, and the invite route refuses
    /// PlatformOwner by design, because a platform account is not something a workspace admin hands out. Both of
    /// those refusals are correct, so the test builds the account in its own database and signs in with it.
    /// </summary>
    private async Task<string?> PlatformOperatorTokenAsync()
    {
        if (_operatorToken is not null) return _operatorToken;
        const string email = "operator-only@alpha.local";
        using (var scope = _factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            if (!await roles.RoleExistsAsync(ComponentRegistry.OperatorRole))
                await roles.CreateAsync(new IdentityRole<Guid>(ComponentRegistry.OperatorRole) { Id = Guid.NewGuid() });
            var user = await users.FindByEmailAsync(email);
            if (user is null)
            {
                user = new AppUser
                {
                    Id = Guid.NewGuid(),
                    TenantId = _factory.AlphaTenantId,
                    FullName = "Platform operator",
                    Email = email,
                    UserName = email,
                    EmailConfirmed = true,
                    IsActive = true
                };
                var created = await users.CreateAsync(user, ApiFactory.MemberPassword);
                Assert.True(created.Succeeded, string.Join("; ", created.Errors.Select(e => e.Description)));
            }
            var granted = await users.AddToRoleAsync(user, ComponentRegistry.OperatorRole);
            Assert.True(granted.Succeeded, string.Join("; ", granted.Errors.Select(e => e.Description)));
        }
        using var client = _factory.Client();
        _operatorToken = await ApiFactory.TokenAsync(client, email, ApiFactory.MemberPassword);
        return _operatorToken;
    }



    /// <summary>
    /// Routes where the handler enforces a rule the map cannot carry, so the map over-reports and the request is
    /// still refused. Enumerated, not ignored: the assertion below fails on any cell that is not written here, so a
    /// new one cannot appear unnoticed. Each entry names the rule the handler applies on top of the route's policy.
    /// </summary>
    private static readonly HashSet<string> KnownHandlerRules = new(StringComparer.Ordinal)
    {
        // Empty on purpose, and it must stay empty. A cell listed here would be a route whose handler refuses what the
        // permission map allows - a client that trusts the map then draws a control that fails on click. When one is
        // found, the route gets the component or the policy it actually enforces; the list does not grow.
    };

    /// <summary>
    /// What the product says this person may reach, route by route: GET /api/permissions/me answers with the
    /// endpoint's own policy, the component the handler asks for, and whether this caller resolves to it. That is
    /// the map the test asserts against, so the allow side is exact rather than assumed from the class. Two code
    /// paths then have to agree: the one that draws the map, and the one that answers the request.
    /// </summary>
    private static async Task<Dictionary<string, bool>> MapForAsync(Api api, Actor actor)
    {
        var map = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        if (actor.Token is null) return map;
        var response = await api.GetAsync("/api/permissions/me", actor.Token);
        if (!response.IsSuccessStatusCode) return map;
        var body = await response.BodyAsync();
        if (!body.TryGetProperty("routes", out var routes) || routes.ValueKind != JsonValueKind.Array) return map;
        foreach (var row in routes.EnumerateArray())
        {
            var method = row.GetProperty("method").GetString();
            var path = row.GetProperty("path").GetString();
            if (method is null || path is null) continue;
            map[$"{method.ToUpperInvariant()} {path.TrimEnd('/')}"] = row.GetProperty("allowed").GetBoolean();
        }
        return map;
    }

    [Fact]
    public async Task Every_role_is_refused_exactly_where_the_product_says_it_would_be()
    {
        var actors = await ActorsAsync();
        var problems = new List<string>();
        var cells = 0;
        var refusedInsideClass = 0;
        using var api = new Api(_factory);

        var platformRoutes = RouteManifest.All
            .Where(route => route.Template.StartsWith("/api/platform", StringComparison.OrdinalIgnoreCase)).ToList();
        var platformAllowed = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var actor in actors)
        {
            var map = await MapForAsync(api, actor);
            platformAllowed[actor.Name] = platformRoutes.Count(route =>
                map.TryGetValue($"{route.Method.ToUpperInvariant()} {route.Template.TrimEnd('/')}", out var yes) && yes);
            if (actor.Token is not null && map.Count == 0)
            {
                problems.Add($"the {actor.Name} could not read /api/permissions/me, so their allow side was not asserted");
                continue;
            }

            foreach (var route in RouteManifest.All)
            {
                cells++;
                var key = $"{route.Method.ToUpperInvariant()} {route.Template.TrimEnd('/')}";
                var expected = actor.Token is null
                    ? route.Auth == Auth.Anonymous
                    : map.TryGetValue(key, out var allowed) ? allowed : route.Auth == Auth.Anonymous;

                var response = await api.SendAsync(new HttpMethod(route.Method), route.Sample, null, actor.Token, ApiFactory.AlphaSlug);
                var code = (int)response.StatusCode;
                var refused = code is 401 or 403;

                if (expected && refused)
                {
                    refusedInsideClass++;
                    if (KnownHandlerRules.Contains($"{actor.Name} {route.Method} {route.Template}")) continue;
                    problems.Add($"{route.Method} {route.Template} answered {code} to the {actor.Name}, but the product's own map allows it");
                }
                else if (!expected && !refused)
                    problems.Add($"{route.Method} {route.Template} answered {code} to the {actor.Name}, but the product's own map refuses it");
            }
        }

        Assert.Equal(RouteManifest.All.Count() * actors.Length, cells);

        // The Platform class, both ways, on actors that differ in nothing else: the operator reaches every platform
        // route and the workspace admin reaches none. Without this the matrix could pass with both refused, which
        // would prove nothing about the class.
        Assert.True(platformRoutes.Count > 0, "the manifest names no platform routes");
        Assert.Equal(platformRoutes.Count, platformAllowed["platform-operator"]);
        Assert.Equal(0, platformAllowed["workspace-admin"]);
        _output.WriteLine($"platform routes: {platformRoutes.Count}; allowed for the operator: {platformAllowed["platform-operator"]}; allowed for a workspace admin: {platformAllowed["workspace-admin"]}");
        _output.WriteLine($"matrix: {RouteManifest.All.Count()} routes x {actors.Length} actors = {cells} cells");
        _output.WriteLine($"disagreements between the map and the answer: {problems.Count} ({refusedInsideClass} allowed-by-map but refused)");
        foreach (var line in problems.Take(50)) _output.WriteLine("  " + line);
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems.Take(60)));
    }
}

/// <summary>
/// Its own application and database, because the matrix calls every route including the ones that write, and the
/// addresses it uses must be this fixture's own.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class RoleRouteCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "role-route-matrix";
}
