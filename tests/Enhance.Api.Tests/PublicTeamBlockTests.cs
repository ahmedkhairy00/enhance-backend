using System.Net;
using System.Text.RegularExpressions;
using System.Text.Json;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Who appears under "meet our advisors" on a workspace's public page.
///
/// <para>The owner's own rule, given on 21 December: Sales and Manager only - no Owner, no Editor - and the block
/// hides itself when nobody matches. The route used to exclude the platform owner's role and publish every other
/// active account, which held only on workspaces shaped like the platform's own: a workspace whose Admin is not the
/// platform owner published its own owner as an advisor, and an Editor published too.</para>
///
/// <para>Three shapes are held here, because a green test on one of them is not the proof: a workspace whose Admin is
/// its own owner publishes nobody; a workspace with advisors publishes the Sales and the Manager and nobody else; and
/// a workspace with only an owner answers with an empty list, which is what makes the block hide rather than render
/// an empty section.</para>
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class PublicTeamBlockTests
{
    private readonly ApiFactory _factory;

    public PublicTeamBlockTests(ApiFactory factory) => _factory = factory;

    private const string Password = "Chosen!Pass1";

    /// <summary>A workspace of this test's own, whose Admin is a workspace Admin and not the platform owner.</summary>
    private async Task<(string Slug, string AdminToken)> WorkspaceAsync(Api api)
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var adminEmail = $"owner-{tag}@team.local";
        var provisioned = await api.PostAsync("/api/platform/workspaces/provision",
            new { companyName = $"Team {tag}", adminEmail }, _factory.OperatorToken);
        Assert.True(provisioned.IsSuccessStatusCode, await provisioned.TextAsync());
        var slug = (await provisioned.BodyAsync()).GetProperty("slug").GetString()!;

        var mail = Directory.GetFiles(_factory.OutboxPath, $"*{adminEmail}*")
            .OrderByDescending(File.GetLastWriteTimeUtc).First();
        var token = Regex.Match(File.ReadAllText(mail), "/reset/([A-Za-z0-9_-]{20,})").Groups[1].Value;
        var set = await api.PostAsync("/api/auth/password/set", new { token, newPassword = Password });
        Assert.True(set.IsSuccessStatusCode, await set.TextAsync());

        var login = await api.PostAsync("/api/auth/login", new { email = adminEmail, password = Password }, null, slug);
        Assert.True(login.IsSuccessStatusCode, await login.TextAsync());
        return (slug, (await login.BodyAsync()).GetProperty("token").GetString()!);
    }

    private async Task AddPersonAsync(Api api, string slug, string token, string fullName, string role)
    {
        var created = await api.PostAsync("/api/admin/users",
            new { email = $"{Guid.NewGuid():N}@team.local", fullName, password = ApiFactory.MemberPassword, role },
            token, slug);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
    }

    private static async Task<List<string>> TeamAsync(Api api, string slug)
    {
        var response = await api.GetAsync("/api/content/team", slug: slug);
        Assert.True(response.IsSuccessStatusCode, await response.TextAsync());
        var body = await response.BodyAsync();
        return body.EnumerateArray().Select(row => row.GetProperty("fullName").GetString()!).ToList();
    }

    [Fact]
    public async Task A_workspace_whose_admin_is_its_own_owner_publishes_no_advisors()
    {
        using var api = new Api(_factory);
        var (slug, _) = await WorkspaceAsync(api);

        // The Admin of a workspace is the workspace's owner. The owner is not an advisor, so a workspace with nobody
        // else has nobody to show - which is the shape that used to publish its owner under "meet our advisors".
        Assert.Empty(await TeamAsync(api, slug));
    }

    [Fact]
    public async Task Only_sales_and_managers_reach_the_public_block()
    {
        using var api = new Api(_factory);
        var (slug, token) = await WorkspaceAsync(api);

        await AddPersonAsync(api, slug, token, "Advisor One", "Sales");
        await AddPersonAsync(api, slug, token, "Advisor Two", "Sales");
        await AddPersonAsync(api, slug, token, "Desk Manager", "Manager");
        await AddPersonAsync(api, slug, token, "Editor Person", "Editor");

        // Ordered by name, and the editor is not on it: the rule is Sales and Manager, not "everybody except the
        // platform owner".
        Assert.Equal(new[] { "Advisor One", "Advisor Two", "Desk Manager" }, await TeamAsync(api, slug));
    }

    [Fact]
    public async Task A_workspace_with_only_an_owner_answers_with_an_empty_list()
    {
        using var api = new Api(_factory);
        var (slug, _) = await WorkspaceAsync(api);

        // Empty rather than absent or null: the public page hides the block on an empty list, and it is the same
        // answer a workspace with no advisors at all gets.
        var response = await api.GetAsync("/api/content/team", slug: slug);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.BodyAsync();
        Assert.Equal(JsonValueKind.Array, body.ValueKind);
        Assert.Equal(0, body.GetArrayLength());
    }
}
