using System.Globalization;
using System.Net;
using System.Text.Json;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// A report's inventory figures follow the person's role, not the route they happen to open: a broker's sold value,
/// pipeline, unit count and average price are computed over the units they work, a manager's over everyone under them
/// and an admin's over everybody. The same person's figures therefore differ by role, and no workspace total leaks into
/// a broker's own report.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ReportsScopeTests
{
    private readonly ApiFactory _factory;

    public ReportsScopeTests(ApiFactory factory) => _factory = factory;

    private static object Unit(string title, decimal price, string status, Guid? agentId) => new
    {
        title, price, status, isPublished = true, isFeatured = false, bedrooms = 3, bathrooms = 2, areaSqm = 140.0,
        city = "Cairo", district = "New Cairo", agentId
    };

    /// <summary>One KPI's number, read back the way the front reads it: a formatted string.</summary>
    private static decimal Kpi(JsonElement report, string key) =>
        decimal.Parse(report.GetProperty("kpis").EnumerateArray()
                .First(k => k.GetProperty("key").GetString() == key)
                .GetProperty("value").GetString()!.Replace(",", ""),
            CultureInfo.InvariantCulture);

    private async Task<(Guid Id, string Token)> BrokerAsync(Api api, string tag)
    {
        var email = $"scope-{tag}-{Guid.NewGuid().ToString("N")[..8]}@alpha.local";
        var created = await api.PostAsync("/api/admin/users",
            new { email, fullName = "Scope " + tag, password = ApiFactory.MemberPassword, role = "Sales" },
            _factory.OperatorToken);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());

        var login = await api.PostAsync("/api/auth/login",
            new { email, password = ApiFactory.MemberPassword }, null, ApiFactory.AlphaSlug);
        Assert.True(login.IsSuccessStatusCode, await login.TextAsync());
        var token = (await login.BodyAsync()).GetProperty("token").GetString()!;

        var me = await (await api.GetAsync("/api/auth/me", token, ApiFactory.AlphaSlug)).BodyAsync();
        return (me.GetProperty("id").GetGuid(), token);
    }

    [Fact]
    public async Task A_broker_reads_their_own_units_and_the_workspace_totals_stay_above_them()
    {
        using var api = new Api(_factory);
        var (firstId, firstToken) = await BrokerAsync(api, "one");
        var (secondId, secondToken) = await BrokerAsync(api, "two");

        var tag = Guid.NewGuid().ToString("N")[..6];
        foreach (var (title, price, status, agent) in new (string, decimal, string, Guid?)[]
                 {
                     ($"Scope sold {tag}", 1_000_000m, "sold", firstId),
                     ($"Scope pipeline {tag}", 9_000_000m, "available", secondId),
                     ($"Scope unassigned {tag}", 5_000_000m, "available", null)
                 })
        {
            var created = await api.PostAsync("/api/admin/properties", Unit(title, price, status, agent),
                _factory.OperatorToken);
            Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        }

        var first = await (await api.GetAsync("/api/admin/reports/mine", firstToken, ApiFactory.AlphaSlug)).BodyAsync();
        var second = await (await api.GetAsync("/api/admin/reports/mine", secondToken, ApiFactory.AlphaSlug)).BodyAsync();

        // Each broker's inventory is the one unit they are the agent on, at its own price, and nothing else.
        Assert.Equal("mine", first.GetProperty("scope").GetString());
        Assert.Equal(1, Kpi(first, "properties"));
        Assert.Equal(1_000_000m, Kpi(first, "soldValue"));
        Assert.Equal(0m, Kpi(first, "pipelineValue"));
        Assert.Equal(1_000_000m, Kpi(first, "avgPrice"));
        Assert.Equal(1, Kpi(first, "users"));
        Assert.Equal($"Scope sold {tag}", Assert.Single(first.GetProperty("bestSelling").EnumerateArray())
            .GetProperty("title").GetString());

        Assert.Equal("mine", second.GetProperty("scope").GetString());
        Assert.Equal(1, Kpi(second, "properties"));
        Assert.Equal(0m, Kpi(second, "soldValue"));
        Assert.Equal(9_000_000m, Kpi(second, "pipelineValue"));
        Assert.Equal(9_000_000m, Kpi(second, "avgPrice"));

        // Their figures differ from each other's, which is the point: neither reads the other's unit or the
        // unassigned one.
        Assert.NotEqual(Kpi(first, "soldValue"), Kpi(second, "soldValue"));
        Assert.NotEqual(Kpi(first, "pipelineValue"), Kpi(second, "pipelineValue"));

        // The map is the workspace's projects plus the units in scope, so a broker's carries no project points.
        Assert.DoesNotContain(first.GetProperty("map").EnumerateArray(),
            point => point.GetProperty("kind").GetString() == "project");

        // A manager and an admin read the aggregate: everyone's units, so more than either broker and the same set
        // through either route.
        var manager = await (await api.GetAsync("/api/admin/reports/mine", _factory.ManagerToken, ApiFactory.AlphaSlug))
            .BodyAsync();
        var team = await (await api.GetAsync("/api/admin/reports", _factory.ManagerToken, ApiFactory.AlphaSlug)).BodyAsync();
        var admin = await (await api.GetAsync("/api/admin/reports", _factory.OperatorToken, ApiFactory.AlphaSlug)).BodyAsync();

        Assert.Equal("workspace", manager.GetProperty("scope").GetString());
        Assert.True(Kpi(manager, "properties") >= 3, "a manager's count covers everyone's units");
        Assert.True(Kpi(manager, "soldValue") > Kpi(first, "soldValue"), "the aggregate holds more sold value than one broker");
        Assert.True(Kpi(manager, "pipelineValue") > Kpi(second, "pipelineValue"));
        Assert.Equal(Kpi(manager, "properties"), Kpi(team, "properties"));
        Assert.Equal(Kpi(manager, "soldValue"), Kpi(team, "soldValue"));
        Assert.Equal(Kpi(manager, "avgPrice"), Kpi(team, "avgPrice"));
        Assert.Equal(Kpi(manager, "properties"), Kpi(admin, "properties"));
        Assert.Equal(Kpi(manager, "soldValue"), Kpi(admin, "soldValue"));
        Assert.Contains(manager.GetProperty("map").EnumerateArray(),
            point => point.GetProperty("kind").GetString() == "project");

        // The broker is still refused the team's set; their own report is the one they hold.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.GetAsync("/api/admin/reports", firstToken, ApiFactory.AlphaSlug)).StatusCode);
    }
}
