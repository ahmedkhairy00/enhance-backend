using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// A workspace has at least one team from the moment it exists. The teams screen is not a screen an owner has to
/// discover before anybody can be assigned anything, and the person who signs for the workspace is its first manager.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class WorkspaceFirstTeamTests
{
    private readonly ApiFactory _factory;

    public WorkspaceFirstTeamTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task A_new_workspace_starts_with_one_team_named_after_its_owner()
    {
        using var api = new Api(_factory);
        var email = $"first-team-{Guid.NewGuid():N}@example.local";

        var signedUp = await api.PostAsync("/api/auth/signup", new
        {
            companyName = "Northwind Brokers",
            fullName = "Nadia Farouk",
            email,
            password = "Northwind2026!x"
        });
        Assert.True(signedUp.IsSuccessStatusCode, await signedUp.TextAsync());

        var login = await api.PostAsync("/api/auth/login", new { email, password = "Northwind2026!x" });
        Assert.True(login.IsSuccessStatusCode, await login.TextAsync());
        var token = (await login.BodyAsync()).GetProperty("token").GetString();
        Assert.False(string.IsNullOrWhiteSpace(token));

        var teams = await (await api.GetAsync("/api/admin/teams", token!)).BodyAsync();
        Assert.Equal(1, teams.GetArrayLength());
        var team = teams[0];
        Assert.Equal("Nadia Farouk's team", team.GetProperty("name").GetString());
        Assert.Equal("Nadia Farouk", team.GetProperty("managerName").GetString());
        Assert.Equal(0, team.GetProperty("memberCount").GetInt32());
    }
}
