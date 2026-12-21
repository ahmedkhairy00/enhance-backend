using System.Net;
using Enhance.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Text.Json;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Step one of teams: the record and the membership, with no scoping switched on. An admin makes a team, names its
/// one manager, moves people in and out, and the move is a single column on the person so every later read follows it.
/// The last test pins the other half of this step: a team that exists changes no answer anywhere yet.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class TeamAdminTests
{
    private readonly ApiFactory _factory;

    public TeamAdminTests(ApiFactory factory) => _factory = factory;

    private static object Body(string name, Guid? manager = null) => new { name, managerUserId = manager };

    private async Task<(Guid Id, string Token, string FullName)> PersonAsync(Api api, string role, string tag)
    {
        var email = $"team-{tag}-{Guid.NewGuid().ToString("N")[..6]}@alpha.local";
        var fullName = $"Team {tag}";
        var created = await api.PostAsync("/api/admin/users",
            new { email, fullName, password = ApiFactory.MemberPassword, role }, _factory.OperatorToken);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var id = (await created.BodyAsync()).GetProperty("id").GetGuid();

        var login = await (await api.PostAsync("/api/auth/login",
            new { email, password = ApiFactory.MemberPassword }, null, ApiFactory.AlphaSlug)).BodyAsync();
        return (id, login.GetProperty("token").GetString()!, fullName);
    }

    private async Task<JsonElement> CreateTeamAsync(Api api, string name, Guid? manager = null)
    {
        var response = await api.PostAsync("/api/admin/teams", Body(name, manager), _factory.OperatorToken,
            ApiFactory.AlphaSlug);
        Assert.True(response.IsSuccessStatusCode, await response.TextAsync());
        var team = await response.BodyAsync();
        // Teams are scoping now, so one left behind would change every later test in the suite.
        api.TrackTeam(team.GetProperty("id").GetGuid());
        return team;
    }

    private async Task<JsonElement> ReadTeamAsync(Api api, Guid id)
    {
        var response = await api.GetAsync($"/api/admin/teams/{id}", _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.True(response.IsSuccessStatusCode, await response.TextAsync());
        return await response.BodyAsync();
    }

    private async Task<JsonElement?> TeamOfAsync(Api api, Guid userId)
    {
        var page = await (await api.GetAsync("/api/admin/users?pageSize=100", _factory.OperatorToken,
            ApiFactory.AlphaSlug)).BodyAsync();
        foreach (var user in page.GetProperty("items").EnumerateArray())
            if (user.GetProperty("id").GetGuid() == userId) return user;
        return null;
    }

    [Fact]
    public async Task An_admin_makes_a_team_names_its_manager_and_moves_people_between_teams()
    {
        using var api = new Api(_factory);
        var tag = Guid.NewGuid().ToString("N")[..6];
        var (managerId, _, managerName) = await PersonAsync(api, "Manager", "mgr" + tag);
        var (sellerId, _, _) = await PersonAsync(api, "Sales", "seller" + tag);

        var north = await CreateTeamAsync(api, $"North {tag}", managerId);
        Assert.Equal($"North {tag}", north.GetProperty("name").GetString());
        Assert.Equal(managerName, north.GetProperty("managerName").GetString());
        Assert.Equal(0, north.GetProperty("memberCount").GetInt32());

        // Moving somebody in: the team lists them and the people list says which team they are on.
        var moved = await api.PutAsync($"/api/admin/users/{sellerId}/team",
            new { teamId = north.GetProperty("id").GetGuid() }, _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.True(moved.IsSuccessStatusCode, await moved.TextAsync());

        var afterJoin = await ReadTeamAsync(api, north.GetProperty("id").GetGuid());
        Assert.Equal(1, afterJoin.GetProperty("memberCount").GetInt32());
        Assert.Equal(sellerId, afterJoin.GetProperty("members")[0].GetProperty("id").GetGuid());
        Assert.Contains("Sales", afterJoin.GetProperty("members")[0].GetProperty("roles").EnumerateArray()
            .Select(r => r.GetString()));

        // The API drops nulls, so a person on no team has no teamId key at all rather than a null one.
        var person = await TeamOfAsync(api, sellerId);
        Assert.True(person!.Value.TryGetProperty("teamId", out var teamId));
        Assert.Equal(north.GetProperty("id").GetGuid(), teamId.GetGuid());
        Assert.Equal($"North {tag}", person!.Value.GetProperty("teamName").GetString());

        // Moving them into another team takes them off the first one: one team per person.
        var south = await CreateTeamAsync(api, $"South {tag}");
        var movedAgain = await api.PutAsync($"/api/admin/users/{sellerId}/team",
            new { teamId = south.GetProperty("id").GetGuid() }, _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.True(movedAgain.IsSuccessStatusCode, await movedAgain.TextAsync());

        Assert.Equal(0, (await ReadTeamAsync(api, north.GetProperty("id").GetGuid())).GetProperty("memberCount").GetInt32());
        Assert.Equal(1, (await ReadTeamAsync(api, south.GetProperty("id").GetGuid())).GetProperty("memberCount").GetInt32());

        // And out of every team.
        var removed = await api.PutAsync($"/api/admin/users/{sellerId}/team", new { teamId = (Guid?)null },
            _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.True(removed.IsSuccessStatusCode, await removed.TextAsync());
        Assert.Equal(0, (await ReadTeamAsync(api, south.GetProperty("id").GetGuid())).GetProperty("memberCount").GetInt32());
        Assert.False((await TeamOfAsync(api, sellerId))!.Value.TryGetProperty("teamId", out _));

        // Removing a team takes nobody's records: the members come off it and the row is marked deleted.
        Assert.Equal(HttpStatusCode.NoContent, (await api.DeleteAsync($"/api/admin/teams/{south.GetProperty("id").GetGuid()}",
            _factory.OperatorToken, ApiFactory.AlphaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync($"/api/admin/teams/{south.GetProperty("id").GetGuid()}",
            _factory.OperatorToken, ApiFactory.AlphaSlug)).StatusCode);
    }

    [Fact]
    public async Task A_team_name_is_unique_whatever_the_casing_and_a_manager_manages_one_team()
    {
        using var api = new Api(_factory);
        var tag = Guid.NewGuid().ToString("N")[..6];
        var (firstManager, _, _) = await PersonAsync(api, "Manager", "one" + tag);
        var (secondManager, _, _) = await PersonAsync(api, "Manager", "two" + tag);
        var (sellerId, _, _) = await PersonAsync(api, "Sales", "notmgr" + tag);

        await CreateTeamAsync(api, $"East {tag}", firstManager);

        // Same name, different casing.
        Assert.Equal(HttpStatusCode.Conflict,
            (await api.PostAsync("/api/admin/teams", Body($"EAST {tag}"), _factory.OperatorToken, ApiFactory.AlphaSlug)).StatusCode);

        // A person manages one team.
        Assert.Equal(HttpStatusCode.Conflict,
            (await api.PostAsync("/api/admin/teams", Body($"West {tag}", firstManager), _factory.OperatorToken,
                ApiFactory.AlphaSlug)).StatusCode);

        // A team is managed by a Manager or an Admin, not by a seller.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await api.PostAsync("/api/admin/teams", Body($"West {tag}", sellerId), _factory.OperatorToken,
                ApiFactory.AlphaSlug)).StatusCode);

        // A second manager can take a team of their own, and a missing name is refused.
        var west = await api.PostAsync("/api/admin/teams", Body($"West {tag}", secondManager), _factory.OperatorToken,
            ApiFactory.AlphaSlug);
        Assert.True(west.IsSuccessStatusCode, await west.TextAsync());
        api.TrackTeam((await west.BodyAsync()).GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.BadRequest,
            (await api.PostAsync("/api/admin/teams", Body("   "), _factory.OperatorToken, ApiFactory.AlphaSlug)).StatusCode);
    }

    /// <summary>
    /// The bug a database created before the model changed carried: a unique index on the manager that counted deleted
    /// teams too, so a removed team kept its manager out of the next one, and the write answered 500. The endpoint's
    /// rule is one live team per manager; the index behind it has to say the same thing.
    /// </summary>
    [Fact]
    public async Task A_database_still_carrying_the_old_manager_index_is_repaired_and_frees_its_manager()
    {
        using var api = new Api(_factory);
        var tag = Guid.NewGuid().ToString("N")[..6];
        var (managerId, _, _) = await PersonAsync(api, "Manager", "repair" + tag);

        // The index a database created before the model changed carries: unique on the pair, over every row, deleted
        // teams included. It is narrowed to this one manager so it can be created on a database that other tests share,
        // which does not change what it enforces for him.
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.ExecuteSqlRawAsync("DROP INDEX IF EXISTS \"IX_Teams_TenantId_ManagerUserId\"");
            await db.Database.ExecuteSqlRawAsync(
                "CREATE UNIQUE INDEX \"IX_Teams_TenantId_ManagerUserId\" ON \"Teams\" (\"TenantId\", \"ManagerUserId\") "
                + $"WHERE \"ManagerUserId\" LIKE '{managerId}'");
        }

        // With that index, a removed team keeps its manager out of the next one.
        var first = await CreateTeamAsync(api, $"Old {tag}", managerId);
        var firstId = first.GetProperty("id").GetGuid();
        api.TrackTeam(firstId);
        Assert.True((await api.DeleteAsync($"/api/admin/teams/{firstId}", _factory.OperatorToken, ApiFactory.AlphaSlug))
            .IsSuccessStatusCode);

        // A conflict with a sentence, not a server error, even before the repair has run.
        var blocked = await api.PostAsync("/api/admin/teams", Body($"New {tag}", managerId), _factory.OperatorToken,
            ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);

        // The repair at start turns the index into the shape the model declares.
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("schema-repair");
            await SchemaPatches.ApplyAsync(db, logger);
            var sql = await db.Database
                .SqlQueryRaw<string>("SELECT sql AS Value FROM sqlite_master WHERE type = 'index' AND name = 'IX_Teams_TenantId_ManagerUserId'")
                .SingleAsync();
            Assert.Contains("UNIQUE", sql);
            Assert.Contains("DeletedAt", sql);
        }

        // And the manager can take the next team.
        var second = await CreateTeamAsync(api, $"New {tag}", managerId);
        api.TrackTeam(second.GetProperty("id").GetGuid());
    }

    [Theory]
    [InlineData("manager")]
    [InlineData("sales")]
    [InlineData("editor")]
    public async Task Only_an_admin_touches_teams(string who)
    {
        using var api = new Api(_factory);
        var token = who switch
        {
            "manager" => _factory.ManagerToken,
            "sales" => _factory.SalesToken,
            _ => _factory.EditorToken
        };

        // A manager reads his own team now, scoped to it; the other roles still read none, and nobody but an admin
        // may change the structure.
        Assert.Equal(who == "manager" ? HttpStatusCode.OK : HttpStatusCode.Forbidden,
            (await api.GetAsync("/api/admin/teams", token, ApiFactory.AlphaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.PostAsync("/api/admin/teams", Body("Anyone's team"), token, ApiFactory.AlphaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.PutAsync($"/api/admin/users/{Guid.NewGuid()}/team", new { teamId = (Guid?)null }, token,
                ApiFactory.AlphaSlug)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await api.GetAsync("/api/admin/teams", null, ApiFactory.AlphaSlug)).StatusCode);
    }

    /// <summary>
    /// This test used to pin the opposite: teams existed and nothing was scoped. The boundary is on now, so it pins
    /// what the manager's board is instead - their team's work and nothing else - and that the reports, which are the
    /// next step, still call the manager's set the workspace's.
    /// </summary>
    [Fact]
    public async Task A_manager_reads_their_team_s_board_and_the_reports_are_still_the_workspace()
    {
        using var api = new Api(_factory);
        var resources = await _factory.ResourcesAsync();
        var tag = Guid.NewGuid().ToString("N")[..6];
        var (managerId, managerToken, _) = await PersonAsync(api, "Manager", "board" + tag);
        var (sellerId, _, _) = await PersonAsync(api, "Sales", "board-seller" + tag);

        var team = await CreateTeamAsync(api, $"Board {tag}", managerId);
        Assert.True((await api.PutAsync($"/api/admin/users/{sellerId}/team",
            new { teamId = team.GetProperty("id").GetGuid() }, _factory.OperatorToken, ApiFactory.AlphaSlug)).IsSuccessStatusCode);

        // One enquiry on the team's desk, handed there by the admin.
        var assigned = await api.PutAsync($"/api/admin/leads/{resources.AlphaLeadId}/owner",
            new { ownerId = sellerId }, _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.True(assigned.IsSuccessStatusCode, await assigned.TextAsync());

        var managerBoard = await (await api.GetAsync("/api/admin/leads?pageSize=100", managerToken, ApiFactory.AlphaSlug)).BodyAsync();
        var adminBoard = await (await api.GetAsync("/api/admin/leads?pageSize=100", _factory.OperatorToken, ApiFactory.AlphaSlug)).BodyAsync();

        // The manager's board is their team's: the enquiry they were given, and none of the workspace's others.
        Assert.Equal(1, managerBoard.GetProperty("total").GetInt32());
        Assert.Equal(resources.AlphaLeadId,
            managerBoard.GetProperty("items")[0].GetProperty("id").GetGuid());
        Assert.True(adminBoard.GetProperty("total").GetInt32() >= managerBoard.GetProperty("total").GetInt32());

        // And the reports follow the same boundary now: the manager's set is their team's, not the workspace's. This
        // test pinned the opposite while step two left the reports workspace-wide on purpose; step four is where the
        // numbers moved onto the team, so the assertion moves with them.
        var reports = await (await api.GetAsync("/api/admin/reports", managerToken, ApiFactory.AlphaSlug)).BodyAsync();
        Assert.Equal("team", reports.GetProperty("scope").GetString());
        Assert.Equal("1", Kpi(reports, "leads"));

        var overview = await (await api.GetAsync("/api/admin/overview", managerToken, ApiFactory.AlphaSlug)).BodyAsync();
        Assert.Equal("team", overview.GetProperty("scope").GetString());
        Assert.Equal(1, overview.GetProperty("leads").GetInt32());
        Assert.True(overview.GetProperty("leadsScope").GetString() == "team", "the enquiries are the team's, and the board says so");
        // The people beside those numbers are the team, not the workspace - and the payload now says so, so the tile
        // can be labelled with whose count it is instead of reading as a workspace total.
        Assert.Equal(2, overview.GetProperty("users").GetInt32());
        Assert.Equal("team", overview.GetProperty("usersScope").GetString());

        // The admin still reads the workspace, and gets the per-team comparison the dashboard shows beside it.
        var adminReports = await (await api.GetAsync("/api/admin/reports", _factory.OperatorToken, ApiFactory.AlphaSlug)).BodyAsync();
        Assert.Equal("workspace", adminReports.GetProperty("scope").GetString());
        Assert.Contains(adminReports.GetProperty("teams").EnumerateArray(),
            row => row.GetProperty("id").GetGuid() == team.GetProperty("id").GetGuid());
    }

    private static string Kpi(System.Text.Json.JsonElement report, string key) =>
        report.GetProperty("kpis").EnumerateArray()
            .First(kpi => kpi.GetProperty("key").GetString() == key).GetProperty("value").GetString()!;
}
