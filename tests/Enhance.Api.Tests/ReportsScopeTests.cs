using System.Globalization;
using System.Net;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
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
        // A person's report is their own book: no headcount sits beside it. The team row belongs to the team's
        // report, where it counts people other than the reader.
        Assert.DoesNotContain(first.GetProperty("kpis").EnumerateArray(),
            kpi => kpi.GetProperty("key").GetString() == "users");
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
        Assert.True(Kpi(manager, "users") >= 1, "the team's report still counts the team");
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

    /// <summary>
    /// The two numbers the dashboard review caught: a month's closed value is the money signed in that month, not
    /// every sold unit in the workspace added up again, and a person's row says which developments they work on.
    /// </summary>
    [Fact]
    public async Task Each_month_closes_what_was_signed_in_it_and_a_person_row_names_their_projects()
    {
        using var api = new Api(_factory);
        var me = await (await api.GetAsync("/api/auth/me", _factory.SalesToken, ApiFactory.AlphaSlug)).BodyAsync();
        var brokerId = me.GetProperty("id").GetGuid();
        var tag = Guid.NewGuid().ToString("N")[..6];

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var project = new Project
            {
                TenantId = _factory.AlphaTenantId, Name = $"Month project {tag}", Slug = $"month-project-{tag}",
                City = "Cairo", District = "New Cairo"
            };
            db.Projects.Add(project);
            await db.SaveChangesAsync();

            var property = new Property
            {
                TenantId = _factory.AlphaTenantId, Slug = $"month-unit-{tag}", Title = $"Month unit {tag}",
                City = "Cairo", District = "New Cairo", Price = 1_000_000m, Currency = "EGP",
                Status = ListingStatus.Available, AgentId = brokerId, ProjectId = project.Id
            };
            db.Properties.Add(property);
            await db.SaveChangesAsync();

            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            foreach (var (monthsAgo, amount) in new[] { (2, 1_500_000m), (1, 4_250_000m) })
            {
                db.Contracts.Add(new Contract
                {
                    TenantId = _factory.AlphaTenantId, ReferenceNumber = $"M-{tag}-{monthsAgo}",
                    PropertyId = property.Id, OwnerId = brokerId, CreatedByUserId = brokerId, Type = ContractType.Sale,
                    Status = ContractStatus.Signed, IssueDate = today.AddMonths(-monthsAgo),
                    SellerName = "Enhance", BuyerName = $"Buyer {monthsAgo}", TotalAmount = amount, Currency = "EGP"
                });
            }
            await db.SaveChangesAsync();
        }

        var report = await (await api.GetAsync("/api/admin/reports/mine", _factory.SalesToken, ApiFactory.AlphaSlug))
            .BodyAsync();

        // Two months, two different sums: the defect was one workspace-wide total repeated against every month.
        var months = report.GetProperty("monthly").EnumerateArray()
            .ToDictionary(row => row.GetProperty("month").GetString()!, row => row.GetProperty("closedValue").GetDecimal());
        var lastMonth = DateOnly.FromDateTime(DateTime.UtcNow).AddMonths(-1).ToString("yyyy-MM");
        var twoMonthsAgo = DateOnly.FromDateTime(DateTime.UtcNow).AddMonths(-2).ToString("yyyy-MM");
        Assert.Equal(4_250_000m, months[lastMonth]);
        Assert.Equal(1_500_000m, months[twoMonthsAgo]);

        // The figure and the row are the same number: the report says one thing about one person's units.
        var reader = report.GetProperty("leaderboard").EnumerateArray()
            .Concat(report.GetProperty("topUsers").EnumerateArray())
            .First(user => user.GetProperty("id").GetGuid() == brokerId);
        Assert.Equal(Kpi(report, "properties"), reader.GetProperty("properties").GetInt32());

        // And the person's row counts the development their units belong to.
        Assert.True(reader.GetProperty("projects").GetInt32() >= 1);
    }
}
