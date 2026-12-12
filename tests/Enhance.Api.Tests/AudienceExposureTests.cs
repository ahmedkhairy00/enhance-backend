using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// GET /api/admin/audiences reports how many people each audience holds: the workspace's staff accounts, the people
/// who enquired, every workspace role with its own count, and the sellers on contracts. The composer is the admin's
/// and the manager's, and an audience is the composer's question asked one step early, so this route answers to the
/// same people - and to nobody else. Those are counts of people, so two questions decide whether it is safe: who may
/// ask it, and which workspace the answer is about.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class AudienceExposureTests
{
    private readonly ApiFactory _factory;

    public AudienceExposureTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task The_manager_who_sends_a_campaign_can_also_read_the_audiences()
    {
        using var api = new Api(_factory);

        var audiences = await api.GetAsync("/api/admin/audiences", _factory.ManagerToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, audiences.StatusCode);
        Assert.True((await audiences.BodyAsync()).GetProperty("users").GetInt32() > 0);

        // And the composer itself, which is the thing the audiences exist for: a manager opens a draft.
        var draft = await api.PostAsync("/api/admin/campaigns", new
        {
            name = "The manager's December letter",
            subject = "Three units worth a look",
            blocks = new object[] { new { type = "text", text = "Hello from the team." } },
            audience = "everyone"
        }, _factory.ManagerToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.Created, draft.StatusCode);

        var id = (await draft.BodyAsync()).GetProperty("id").GetGuid();
        var delete = await api.DeleteAsync($"/api/admin/campaigns/{id}", _factory.ManagerToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
    }

    [Fact]
    public async Task A_salesperson_cannot_ask_how_many_people_and_leads_the_workspace_holds()
    {
        using var api = new Api(_factory);

        // A broker now composes, so he is answered with the audiences he may use and nothing else: his own enquiries
        // and his own VIPs. The workspace's staff, its role list and typed addresses are not his to enumerate, and they
        // come back as unavailable rather than as counts. An Editor and a Customer still reach neither.
        var broker = await (await api.GetAsync("/api/admin/audiences", _factory.SalesToken, ApiFactory.AlphaSlug)).BodyAsync();
        Assert.Equal(new[] { "leads", "vip" },
            broker.GetProperty("allowedAudiences").EnumerateArray().Select(v => v.GetString()!).ToArray());
        Assert.Equal(0, broker.GetProperty("users").GetInt32());
        Assert.Empty(broker.GetProperty("roles").EnumerateArray());

        foreach (var token in new[] { _factory.EditorToken, _factory.CustomerToken })
        {
            var refused = await api.GetAsync("/api/admin/audiences", token, ApiFactory.AlphaSlug);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

            var draft = await api.PostAsync("/api/admin/campaigns", new
            {
                name = "Not mine to send", subject = "Not mine to send",
                blocks = new object[] { new { type = "text", text = "Hello." } }, audience = "everyone"
            }, token, ApiFactory.AlphaSlug);
            Assert.Equal(HttpStatusCode.Forbidden, draft.StatusCode);
        }

        // A broker reaches the composer but cannot address the workspace from it.
        var brokerDraft = await api.PostAsync("/api/admin/campaigns", new
        {
            name = "Not mine to send", subject = "Not mine to send",
            blocks = new object[] { new { type = "text", text = "Hello." } }, audience = "everyone"
        }, _factory.SalesToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.BadRequest, brokerDraft.StatusCode);

        var anonymous = await api.GetAsync("/api/admin/audiences", null, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [Fact]
    public async Task A_manager_reads_their_own_workspace_and_no_other()
    {
        using var api = new Api(_factory);

        var own = await api.GetAsync("/api/admin/audiences", _factory.ManagerToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        var alphaUsers = (await own.BodyAsync()).GetProperty("users").GetInt32();

        // The address does not choose the workspace: asked on beta's address, a manager of alpha still reads alpha.
        var addressed = await api.GetAsync("/api/admin/audiences", _factory.ManagerToken, ApiFactory.BetaSlug);
        Assert.Equal(HttpStatusCode.OK, addressed.StatusCode);
        Assert.Equal(alphaUsers, (await addressed.BodyAsync()).GetProperty("users").GetInt32());

        // The header may confirm the token's workspace and nothing else, so naming another one is refused outright.
        var header = await api.GetAsync("/api/admin/audiences", _factory.ManagerToken, ApiFactory.AlphaSlug,
            tenantHeader: ApiFactory.BetaSlug);
        Assert.Equal(HttpStatusCode.Forbidden, header.StatusCode);
        Assert.Contains("not the workspace this token was signed for",
            (await header.BodyAsync()).GetProperty("detail").GetString());
    }

    [Fact]
    public async Task An_empty_role_is_reported_at_zero_and_the_platform_account_is_not_a_row()
    {
        using var api = new Api(_factory);
        var response = await api.GetAsync("/api/admin/audiences", _factory.BetaAdminToken, ApiFactory.BetaSlug);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // Beta's workspace is one person: the other roles are still listed, at zero, so an empty audience reads as
        // empty before the send instead of a group that quietly sends to nobody.
        var roles = (await response.BodyAsync()).GetProperty("roles").EnumerateArray().ToList();
        Assert.Contains(roles, row => row.GetProperty("role").GetString() == "Admin" && row.GetProperty("count").GetInt32() == 1);
        Assert.Contains(roles, row => row.GetProperty("role").GetString() == "Manager" && row.GetProperty("count").GetInt32() == 0);
        Assert.Contains(roles, row => row.GetProperty("role").GetString() == "Customer" && row.GetProperty("count").GetInt32() == 0);

        // PlatformOwner is a platform account, not a group a sender can mail, and the seeded workspace has one: it
        // must not appear here, or an admin learns from their own screen that the platform holds an account inside
        // their workspace.
        var alpha = await api.GetAsync("/api/admin/audiences", _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, alpha.StatusCode);
        var alphaRoles = (await alpha.BodyAsync()).GetProperty("roles").EnumerateArray()
            .Select(row => row.GetProperty("role").GetString()).ToList();
        Assert.DoesNotContain("PlatformOwner", alphaRoles);
        Assert.Equal(new[] { "Admin", "Customer", "Editor", "Manager", "Sales" }, alphaRoles.OrderBy(name => name));
    }
}
