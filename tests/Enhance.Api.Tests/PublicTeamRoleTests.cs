using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// "Meet our advisors" is a public page's claim about who a visitor would deal with. It listed every active account in
/// the workspace, so internal staff - a test account, an editor, the owner's own account - were published as advisors,
/// and the only way to take somebody off the page was to switch their account off, which also stops them working.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class PublicTeamRoleTests
{
    private readonly ApiFactory _factory;

    public PublicTeamRoleTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task The_public_team_lists_salespeople_and_managers_and_nobody_else()
    {
        using var api = new Api(_factory);

        var sales = await (await api.GetAsync("/api/auth/me", _factory.SalesToken)).BodyAsync();
        var salesName = sales.GetProperty("fullName").GetString();
        var owner = await (await api.GetAsync("/api/auth/me", _factory.OperatorToken)).BodyAsync();
        var ownerName = owner.GetProperty("fullName").GetString();

        var response = await api.GetAsync("/api/content/team");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var rows = await response.BodyAsync();
        var names = rows.EnumerateArray().Select(row => row.GetProperty("fullName").GetString()).ToList();

        Assert.Contains(salesName, names);
        Assert.DoesNotContain(ownerName, names);

        // Nobody on the list is anything but a salesperson or a manager: the block is a claim about the people a
        // visitor would deal with, and an admin or an editor is not one of them.
        foreach (var name in names)
        {
            var roles = await RolesOfAsync(api, name!);
            Assert.True(roles.Any(role => role is "Sales" or "Manager"),
                $"{name} is on the public team block but holds {string.Join(", ", roles)}");
        }
    }

    private async Task<List<string>> RolesOfAsync(Api api, string fullName)
    {
        var users = await (await api.GetAsync("/api/admin/users?pageSize=100", _factory.OperatorToken)).BodyAsync();
        return users.GetProperty("items").EnumerateArray()
            .Where(row => row.GetProperty("fullName").GetString() == fullName)
            .SelectMany(row => row.GetProperty("roles").EnumerateArray().Select(r => r.GetString()!))
            .ToList();
    }
}
