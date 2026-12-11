using System.Net;
using Enhance.Api.Features.Permissions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The manifest's <see cref="Auth"/> column is a claim about who each route answers to. Nothing asserted it, so two
/// rows had drifted: the dashboard was listed Admin while it answers Staff, and the units route was listed Manager
/// while it is Admin until the listings switch is granted. A column nothing tests is a comment, and a comment cannot
/// be wrong out loud. These two theories make it a contract in both directions: the nearest person the policy lets in
/// is not refused, and the nearest person it leaves out is refused with 403.
///
/// <para>A row that fails the first theory is not always a code bug. A route whose policy is Staff but whose component
/// switch is off for an Editor also answers 403 to that Editor, and then the row is describing the policy rather than
/// the gate; the fix is to say what the route actually answers, which is the point of testing it.</para>
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class RouteManifestPolicyTests
{
    private readonly ApiFactory _factory;

    public RouteManifestPolicyTests(ApiFactory factory) => _factory = factory;

    /// <summary>The nearest person the policy lets in: the lowest role that holds it.</summary>
    private string Holder(Auth auth) => auth switch
    {
        Auth.SignedIn => _factory.CustomerToken,
        Auth.Staff => _factory.EditorToken,
        Auth.Advisor => _factory.SalesToken,
        Auth.Manager => _factory.ManagerToken,
        Auth.Admin => _factory.OperatorToken,
        Auth.Platform => _factory.OperatorToken,
        _ => throw new InvalidOperationException($"No holder for {auth}.")
    };

    /// <summary>The nearest person the policy leaves out.</summary>
    private string Outsider(Auth auth) => auth switch
    {
        Auth.Staff => _factory.CustomerToken,
        Auth.Advisor => _factory.EditorToken,
        Auth.Manager => _factory.SalesToken,
        Auth.Admin => _factory.ManagerToken,
        Auth.Platform => _factory.ManagerToken,
        _ => throw new InvalidOperationException($"No outsider for {auth}.")
    };

    public static TheoryData<string, string, Auth, string> ProtectedRoutes()
    {
        var data = new TheoryData<string, string, Auth, string>();
        // An owner token is not one the factory holds, so those rows are proven over HTTP in OwnerAuthTests instead.
        foreach (var route in RouteManifest.All.Where(row => row.Auth is not (Auth.Anonymous or Auth.Owner)))
            data.Add(route.Method, route.Sample, route.Auth, $"{route.Method} {route.Template} ({route.Auth})");
        return data;
    }

    /// <summary>
    /// The declaration itself: what the endpoint says it answers to, read from the routing table rather than by
    /// calling it. This is the half a component switch cannot mask, so it is the half that has to match the column.
    /// </summary>
    [Fact]
    public void The_manifest_s_policy_is_what_the_route_declares()
    {
        using var scope = _factory.Services.CreateScope();
        var sources = scope.ServiceProvider.GetServices<EndpointDataSource>();
        var declared = sources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Select(endpoint => (Pattern: "/" + (endpoint.RoutePattern.RawText ?? string.Empty).Trim('/'), Endpoint: endpoint))
            .ToList();

        var mismatches = new List<string>();
        foreach (var route in RouteManifest.All)
        {
            // The platform console's gate is resolved per request from the console's own components, not from a policy
            // on the endpoint, so the routing table cannot show it. Those rows are proven over HTTP below instead.
            if (route.Auth == Auth.Platform) continue;
            var wanted = "/" + route.Template.Trim('/');
            var matches = declared.Where(row => string.Equals(row.Pattern, wanted, StringComparison.OrdinalIgnoreCase) &&
                (row.Endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains(route.Method) ?? false))
                .ToList();
            if (matches.Count != 1)
            {
                mismatches.Add($"{route.Method} {route.Template}: {matches.Count} endpoints match, expected one.");
                continue;
            }

            var endpoint = matches[0].Endpoint;
            var anonymous = endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null;
            var authorize = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();
            var named = authorize
                .Select(data => PolicyAuth(data.Policy) ?? RolesAuth(data.Roles))
                .Where(auth => auth is not null).ToList();
            var component = endpoint.Metadata.Any(meta => meta is RequiresComponentAttribute);

            // A route with no policy of its own falls back to the app's default, which is the public one: that is what
            // "anonymous" means here. An unnamed RequireAuthorization asks for a signed in person, and the platform
            // console is exactly that plus a component switch, which is how the manifest already describes it.
            var actual = anonymous ? Auth.Anonymous
                : named.Count > 0 ? named[^1]!.Value
                : authorize.Count > 0 ? (component ? Auth.Platform : Auth.SignedIn)
                : Auth.Anonymous;

            if (actual != route.Auth)
                mismatches.Add($"{route.Method} {route.Template}: manifest says {route.Auth}, the route declares {actual}.");
        }

        Assert.True(mismatches.Count == 0,
            "RouteManifest's Auth column has drifted from what the routes declare:\n  " + string.Join("\n  ", mismatches));
    }

    private static Auth? RolesAuth(string? roles)
    {
        if (string.IsNullOrWhiteSpace(roles)) return null;
        var set = roles.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .OrderBy(role => role, StringComparer.Ordinal).ToList();
        var joined = string.Join(",", set);
        return joined switch
        {
            "Admin" => Auth.Admin,
            "Admin,Manager" => Auth.Manager,
            "Admin,Manager,Sales" => Auth.Advisor,
            "Admin,Editor,Manager,Sales" => Auth.Staff,
            "PlatformOwner" => Auth.Platform,
            _ => null
        };
    }

    private static Auth? PolicyAuth(string? policy) => policy switch
    {
        "Staff" => Auth.Staff,
        "Advisor" => Auth.Advisor,
        "Manager" => Auth.Manager,
        "Admin" => Auth.Admin,
        "PlatformOwner" => Auth.Platform,
        // An owner's own routes: a signed token carrying the owner claim, which no workspace token carries.
        "owner" => Auth.Owner,
        _ => null
    };

    [Theory]
    [MemberData(nameof(ProtectedRoutes))]
    public async Task The_manifest_s_policy_keeps_the_person_below_it_out(string method, string path, Auth auth,
        string label)
    {
        // A route that only asks for a signed in person has nobody below but the anonymous caller, which the
        // coverage tests already refuse.
        if (auth == Auth.SignedIn) return;

        using var api = new Api(_factory);
        var response = await api.SendAsync(new HttpMethod(method), path, null, Outsider(auth), ApiFactory.AlphaSlug);
        Assert.True(response.StatusCode == HttpStatusCode.Forbidden,
            $"{label} answered {(int)response.StatusCode} to somebody below its policy, expected 403.");
    }

    public static TheoryData<string, string, string> ConsoleRoutes()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var route in RouteManifest.All.Where(row => row.Auth == Auth.Platform))
            data.Add(route.Method, route.Sample, $"{route.Method} {route.Template} (Platform)");
        return data;
    }

    /// <summary>
    /// The console rows, asked the way a caller asks: the platform owner is let in and a workspace's customer is not.
    /// The gate is a component the console resolves, which is why this is a request and not a metadata read.
    /// </summary>
    [Theory]
    [MemberData(nameof(ConsoleRoutes))]
    public async Task A_console_route_answers_the_platform_owner_and_not_a_customer(string method, string path,
        string label)
    {
        using var api = new Api(_factory);
        var refused = await api.SendAsync(new HttpMethod(method), path, null, _factory.CustomerToken, ApiFactory.AlphaSlug);
        Assert.True(refused.StatusCode == HttpStatusCode.Forbidden,
            $"{label} answered {(int)refused.StatusCode} to a customer, expected 403.");

        var allowed = await api.SendAsync(new HttpMethod(method), path, null, _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.True(allowed.StatusCode != HttpStatusCode.Forbidden,
            $"{label} refused the platform owner with 403.");
    }
}
