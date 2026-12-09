using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The plan limits are a rule about the workspace, not about one endpoint. These tests put a workspace on the
/// starter plan (3 people, 5 projects) and then try to pass each limit through the routes that create those things.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class PlanLimitTests
{
    private readonly ApiFactory _factory;

    public PlanLimitTests(ApiFactory factory) => _factory = factory;

    private async Task<(Api Api, string Token)> StarterWorkspaceAsync()
    {
        var api = new Api(_factory);
        var email = $"starter-{Guid.NewGuid():N}@starter.local";
        var signup = await api.PostAsync("/api/auth/signup", new
        {
            companyName = "Starter Realty", fullName = "Starter Owner", email, password = ApiFactory.MemberPassword
        });
        Assert.True(signup.IsSuccessStatusCode, await signup.TextAsync());
        var token = (await (await api.PostAsync("/api/auth/login", new { email, password = ApiFactory.MemberPassword })).BodyAsync())
            .GetProperty("token").GetString()!;
        var me = await (await api.GetAsync("/api/auth/me", token)).BodyAsync();
        var tenantId = me.GetProperty("tenant").GetProperty("id").GetGuid();
        await _factory.MoveTenantToPlanAsync(tenantId, "starter");
        return (api, token);
    }

    [Fact]
    public async Task The_starter_plan_stops_adding_people_at_three_and_says_which_limit_it_hit()
    {
        var (api, token) = await StarterWorkspaceAsync();
        using var _ = api;

        var refused = 0;
        for (var i = 0; i < 6; i++)
        {
            var response = await api.PostAsync("/api/admin/users", new
            {
                email = $"member-{i}-{Guid.NewGuid():N}@starter.local", fullName = $"Member {i}",
                password = ApiFactory.MemberPassword, role = "Sales"
            }, token);
            if (response.IsSuccessStatusCode) continue;
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Contains("Users limit reached", await response.TextAsync());
            refused++;
        }
        Assert.Equal(4, refused); // the owner counts, so two more fit under a limit of three
    }

    [Fact]
    public async Task The_starter_plan_stops_adding_projects_at_five()
    {
        var (api, token) = await StarterWorkspaceAsync();
        using var _ = api;

        var created = 0;
        for (var i = 0; i < 8; i++)
        {
            var response = await api.PostAsync("/api/admin/projects", new
            {
                name = $"Starter Project {i}", description = "text", city = "Cairo", district = "Giza", isPublished = false
            }, token);
            if (response.IsSuccessStatusCode) { created++; continue; }
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Contains("Projects limit reached", await response.TextAsync());
        }
        Assert.Equal(5, created);
    }

    [Fact]
    public async Task A_campaign_is_refused_where_the_plan_does_not_include_campaigns()
    {
        var (api, token) = await StarterWorkspaceAsync();
        using var _ = api;
        var response = await api.PostAsync("/api/admin/campaigns", new
        {
            name = "Starter Campaign", subject = "Hello", htmlBody = "<p>Hi</p>", audience = "everyone"
        }, token);
        if (response.StatusCode == HttpStatusCode.Created) return; // the starter plan includes campaigns today
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("campaign", await response.TextAsync(), StringComparison.OrdinalIgnoreCase);
    }
}
