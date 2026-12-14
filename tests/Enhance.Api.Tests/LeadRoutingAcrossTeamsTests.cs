using System.Net;
using System.Text.Json;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// A workspace that has teams still has to give a workspace-level enquiry to a salesperson. The unit's team decides
/// who owns an enquiry about a unit; an enquiry that names no unit has no team, and before this it went to the admin,
/// which meant a workspace's own contact page handed every enquiry to its owner and the brokers got none.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class LeadRoutingAcrossTeamsTests
{
    private readonly ApiFactory _factory;

    public LeadRoutingAcrossTeamsTests(ApiFactory factory) => _factory = factory;

    private sealed record Workspace(Api Api, string OwnerToken, Guid OwnerId);

    /// A workspace shaped like the live one: an owner, a manager, two brokers and two teams.
    private async Task<(Workspace Workspace, string ManagerToken, List<(Guid Id, string Name)> Brokers)> HierarchyAsync()
    {
        var api = new Api(_factory);
        var email = $"routing-{Guid.NewGuid():N}@routing.local";
        var signup = await api.PostAsync("/api/auth/signup", new
        {
            companyName = "Routing Realty", fullName = "Routing Owner", email, password = ApiFactory.MemberPassword
        });
        Assert.True(signup.IsSuccessStatusCode, await signup.TextAsync());

        var ownerToken = (await (await api.PostAsync("/api/auth/login",
            new { email, password = ApiFactory.MemberPassword })).BodyAsync()).GetProperty("token").GetString()!;
        var me = await (await api.GetAsync("/api/auth/me", ownerToken)).BodyAsync();
        var ownerId = me.GetProperty("id").GetGuid();
        var slug = me.GetProperty("tenant").GetProperty("slug").GetString()!;

        // The workspace starts with one team managed by its owner; these scenarios build their own teams by hand.
        var starting = await (await api.GetAsync("/api/admin/teams", ownerToken)).BodyAsync();
        foreach (var team in starting.EnumerateArray())
            Assert.True((await api.DeleteAsync($"/api/admin/teams/{team.GetProperty("id").GetGuid()}", ownerToken)).IsSuccessStatusCode);

        async Task<(Guid Id, string Token, string Name)> PersonAsync(string role, string name)
        {
            var personEmail = $"routing-{Guid.NewGuid().ToString("N")[..8]}@routing.local";
            var created = await api.PostAsync("/api/admin/users",
                new { email = personEmail, fullName = name, password = ApiFactory.MemberPassword, role, jobTitle = "Broker" },
                ownerToken, slug);
            Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
            var id = (await created.BodyAsync()).GetProperty("id").GetGuid();
            var token = (await (await api.PostAsync("/api/auth/login",
                new { email = personEmail, password = ApiFactory.MemberPassword })).BodyAsync())
                .GetProperty("token").GetString()!;
            return (id, token, name);
        }

        var manager = await PersonAsync("Manager", "Routing Manager");
        var secondManager = await PersonAsync("Manager", "Routing Manager Two");
        var first = await PersonAsync("Sales", "Broker One");
        var second = await PersonAsync("Sales", "Broker Two");

        // One person manages one team, which is why the live workspace has two managers for its two teams. The names
        // carry a tag because the test database is shared and a team left behind by an earlier run would make the
        // manager look like he already manages one.
        Assert.NotEqual(manager.Id, secondManager.Id);
        var tag = Guid.NewGuid().ToString("N")[..6];
        foreach (var (name, lead) in new[] { ($"North {tag}", (Guid?)manager.Id), ($"South {tag}", (Guid?)secondManager.Id) })
        {
            var team = await api.PostAsync("/api/admin/teams", new { name, managerUserId = lead }, ownerToken, slug);
            Assert.True(team.IsSuccessStatusCode, await team.TextAsync());
            api.TrackTeam((await team.BodyAsync()).GetProperty("id").GetGuid());
        }

        return (new Workspace(api, ownerToken, ownerId), manager.Token,
            new List<(Guid, string)> { (first.Id, first.Name), (second.Id, second.Name) });
    }

    [Fact]
    public async Task A_workspace_enquiry_goes_to_the_least_busy_broker_and_not_to_the_owner()
    {
        var (workspace, _, brokers) = await HierarchyAsync();
        using var api = workspace.Api;
        var me = await (await api.GetAsync("/api/auth/me", workspace.OwnerToken)).BodyAsync();
        var slug = me.GetProperty("tenant").GetProperty("slug").GetString()!;

        var tag = Guid.NewGuid().ToString("N")[..6];
        for (var i = 1; i <= 3; i++)
        {
            var submitted = await api.PostAsync("/api/leads", new
            {
                name = $"Visitor {i} {tag}", email = $"visitor{i}-{tag}@example.com",
                phone = "+201000000001", message = "I would like to see the flat on the third floor.",
                source = "website"
            }, null, slug);
            Assert.True(submitted.IsSuccessStatusCode, await submitted.TextAsync());
        }

        var listed = await (await api.GetAsync("/api/admin/leads?pageSize=100", workspace.OwnerToken, slug)).BodyAsync();
        var mine = listed.GetProperty("items").EnumerateArray()
            .Where(l => (l.GetProperty("name").GetString() ?? string.Empty).EndsWith(tag))
            .Select(l => new
            {
                OwnerId = l.GetProperty("ownerId").GetString(),
                Owner = l.GetProperty("ownerName").GetString(),
                Reason = l.GetProperty("routingReason").GetString()
            })
            .ToList();

        Assert.Equal(3, mine.Count);

        // Not the owner, and not left in the pool.
        Assert.DoesNotContain(mine, lead => lead.OwnerId == workspace.OwnerId.ToString());
        Assert.DoesNotContain(mine, lead => lead.OwnerId is null);

        // The two brokers between them, and the third to whichever is carrying fewer.
        var counts = mine.GroupBy(lead => lead.OwnerId).ToDictionary(g => g.Key!, g => g.Count());
        Assert.Equal(2, counts.Count);
        Assert.All(counts.Keys, id => Assert.Contains(id, brokers.Select(b => b.Id.ToString())));
        Assert.Equal(new[] { 1, 2 }, counts.Values.OrderBy(v => v).ToArray());

        Assert.All(mine, lead => Assert.Contains("across the workspace", lead.Reason));
    }

    [Fact]
    public async Task A_broker_may_not_reach_the_site_editing_routes_and_a_manager_may()
    {
        using var api = new Api(_factory);
        var paths = new[] { "/api/admin/content/settings", "/api/admin/content/hero", "/api/admin/content/pages" };

        foreach (var (token, expected) in new[] { (_factory.SalesToken, false), (_factory.ManagerToken, true) })
        {
            var me = await (await api.GetAsync("/api/permissions/me", token, ApiFactory.AlphaSlug)).BodyAsync();
            var routes = me.GetProperty("routes").EnumerateArray().ToList();
            foreach (var path in paths)
            {
                var row = routes.FirstOrDefault(r => r.GetProperty("path").GetString() == path);
                Assert.True(row.ValueKind != JsonValueKind.Undefined, $"{path} is not in the permissions answer");
                Assert.Equal(expected, row.GetProperty("allowed").GetBoolean());
                // Refused by whichever gate answers first: the Manager policy on the group, or the admin.content
                // component behind it. Both stand after #82 and #85 are merged, and either is a true refusal.
                if (!expected) Assert.Contains(row.GetProperty("because").GetString(), new[] { "component", "role" });
                else Assert.Equal("allowed", row.GetProperty("because").GetString());
            }
        }
    }

    [Fact]
    public async Task A_manager_may_read_the_screens_his_team_works_on()
    {
        var (workspace, managerToken, _) = await HierarchyAsync();
        using var api = workspace.Api;
        var slug = (await (await api.GetAsync("/api/auth/me", workspace.OwnerToken)).BodyAsync())
            .GetProperty("tenant").GetProperty("slug").GetString()!;

        // The catalogue is a manager's by default now, so both of these answer 200.
        foreach (var path in new[] { "/api/admin/properties", "/api/admin/projects", "/api/admin/teams" })
        {
            var response = await api.GetAsync(path, managerToken, slug);
            Assert.True(response.StatusCode == HttpStatusCode.OK,
                $"A manager got {(int)response.StatusCode} from {path}: {await response.TextAsync()}");
        }

        // His own team, and only his own: the read routes take the Manager policy and every row is scoped to the
        // caller. The admin still sees both teams in the same workspace.
        var managerTeams = await (await api.GetAsync("/api/admin/teams", managerToken, slug)).BodyAsync();
        var managerNames = managerTeams.EnumerateArray().Select(t => t.GetProperty("name").GetString()).ToList();
        Assert.Single(managerNames);
        Assert.StartsWith("North ", managerNames[0]);

        var ownerTeams = await (await api.GetAsync("/api/admin/teams", workspace.OwnerToken, slug)).BodyAsync();
        Assert.Equal(2, ownerTeams.GetArrayLength());

        // A team he does not manage is not found rather than forbidden, so it does not confirm the team exists.
        var otherTeamId = ownerTeams.EnumerateArray()
            .First(t => (t.GetProperty("name").GetString() ?? string.Empty).StartsWith("South "))
            .GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NotFound,
            (await api.GetAsync($"/api/admin/teams/{otherTeamId}", managerToken, slug)).StatusCode);

        // People stay the admin's: that route asks for the Admin role before any component is consulted.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.GetAsync("/api/admin/users", managerToken, slug)).StatusCode);
    }
}
