using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// /api/permissions/me answers "what may this person read", not "which switches does this workspace own". The proof
/// is not that the list looks right: it is that every route the answer calls refused really does refuse that person,
/// and every route it calls allowed really does answer them.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ScreenAccessTests
{
    private readonly ApiFactory _factory;

    public ScreenAccessTests(ApiFactory factory) => _factory = factory;

    private static string Sample(string template) =>
        Regex.Replace(template, "{[^}]+}", "11111111-2222-3333-4444-555555555555");

    private static List<JsonElement> Routes(JsonElement me) =>
        me.GetProperty("routes").EnumerateArray().ToList();

    private static string? Component(JsonElement route) =>
        route.TryGetProperty("component", out var value) ? value.GetString() : null;

    private static JsonElement Route(List<JsonElement> routes, string method, string path) =>
        routes.Single(r => r.GetProperty("method").GetString() == method &&
                           string.Equals(r.GetProperty("path").GetString(), path, StringComparison.OrdinalIgnoreCase));

    [Fact]
    public async Task A_customer_is_told_what_is_refused_and_the_api_refuses_exactly_that()
    {
        using var api = new Api(_factory);
        var me = await (await api.GetAsync("/api/permissions/me", _factory.CustomerToken, ApiFactory.AlphaSlug)).BodyAsync();
        var routes = Routes(me);
        Assert.NotEmpty(routes);

        var users = Route(routes, "GET", "/api/admin/users");
        Assert.False(users.GetProperty("allowed").GetBoolean());
        Assert.Equal("role", users.GetProperty("because").GetString());

        var refused = routes
            .Where(r => r.GetProperty("method").GetString() == "GET")
            .Where(r => r.GetProperty("path").GetString()!.StartsWith("/api/admin", StringComparison.OrdinalIgnoreCase))
            .Where(r => !r.GetProperty("allowed").GetBoolean())
            .Select(r => r.GetProperty("path").GetString()!)
            .Distinct()
            .ToList();
        Assert.NotEmpty(refused);

        foreach (var path in refused)
        {
            var response = await api.GetAsync(Sample(path), _factory.CustomerToken, ApiFactory.AlphaSlug);
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden,
                $"the answer says a Customer is refused {path}, but the API answered {(int)response.StatusCode}");
        }
    }

    [Fact]
    public async Task A_sales_person_is_told_what_they_may_read_and_the_api_answers_that_way()
    {
        using var api = new Api(_factory);
        var me = await (await api.GetAsync("/api/permissions/me", _factory.SalesToken, ApiFactory.AlphaSlug)).BodyAsync();
        var routes = Routes(me);

        var viewings = Route(routes, "GET", "/api/admin/viewings");
        Assert.True(viewings.GetProperty("allowed").GetBoolean());
        Assert.Equal(HttpStatusCode.OK,
            (await api.GetAsync("/api/admin/viewings", _factory.SalesToken, ApiFactory.AlphaSlug)).StatusCode);

        var users = Route(routes, "GET", "/api/admin/users");
        Assert.False(users.GetProperty("allowed").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.GetAsync("/api/admin/users", _factory.SalesToken, ApiFactory.AlphaSlug)).StatusCode);

        // A public route is not in the answer at all: everyone may reach it, so it is not this person's question.
        Assert.DoesNotContain(routes, r => r.GetProperty("path").GetString() == "/api/properties");
    }

    [Fact]
    public async Task Switching_a_screen_off_for_a_role_turns_the_answer_and_the_api_off_together()
    {
        using var api = new Api(_factory);
        // Campaigns sit behind the Manager policy and the admin.campaigns switch, so a Manager passes the role and
        // the switch is what decides: that is the layer this test is about.
        var set = await api.PutAsync("/api/admin/permissions/role/Manager/admin.campaigns",
            new { isVisible = false }, _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.True(set.IsSuccessStatusCode, await set.TextAsync());

        try
        {
            var me = await (await api.GetAsync("/api/permissions/me", _factory.ManagerToken, ApiFactory.AlphaSlug)).BodyAsync();
            var campaigns = Routes(me).Where(r => Component(r) == "admin.campaigns").ToList();
            Assert.NotEmpty(campaigns);
            Assert.All(campaigns, r =>
            {
                Assert.False(r.GetProperty("allowed").GetBoolean());
                Assert.Equal("component", r.GetProperty("because").GetString());
            });

            var sample = campaigns.First(r => r.GetProperty("method").GetString() == "GET");
            var refused = await api.GetAsync(Sample(sample.GetProperty("path").GetString()!), _factory.ManagerToken, ApiFactory.AlphaSlug);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

            // The same person still reaches what was not switched off.
            Assert.True(Route(Routes(me), "GET", "/api/admin/viewings").GetProperty("allowed").GetBoolean());
        }
        finally
        {
            var restore = await api.PutAsync("/api/admin/permissions/role/Manager/admin.campaigns",
                new { isVisible = true }, _factory.OperatorToken, ApiFactory.AlphaSlug);
            Assert.True(restore.IsSuccessStatusCode, await restore.TextAsync());
        }
    }

    [Fact]
    public async Task A_signed_out_caller_gets_the_switches_but_not_the_route_list()
    {
        using var api = new Api(_factory);
        var me = await (await api.GetAsync("/api/permissions/me", slug: ApiFactory.AlphaSlug)).BodyAsync();
        Assert.Equal(0, me.GetProperty("routes").GetArrayLength());
        Assert.True(me.GetProperty("components").GetArrayLength() > 0);
    }
}
