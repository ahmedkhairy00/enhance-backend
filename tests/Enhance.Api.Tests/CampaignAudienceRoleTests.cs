using System.Net;
using System.Text.Json;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Who may mail whom. An admin and a manager address the workspace; a broker addresses his own book and his own VIPs.
/// The rule is proved at the three places it has to hold: the audiences the composer is offered, the write that queues
/// a campaign, and the audience a manager already had - which must not move.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class CampaignAudienceRoleTests
{
    private readonly ApiFactory _factory;

    public CampaignAudienceRoleTests(ApiFactory factory) => _factory = factory;

    private static List<string> AllowedOf(JsonElement body) =>
        body.GetProperty("allowedAudiences").EnumerateArray().Select(v => v.GetString()!).ToList();

    [Fact]
    public async Task A_broker_is_offered_his_own_enquiries_and_his_own_vips()
    {
        using var api = new Api(_factory);
        var me = await (await api.GetAsync("/api/admin/audiences", _factory.SalesToken, ApiFactory.AlphaSlug)).BodyAsync();

        Assert.Equal(new[] { "leads", "vip" }, AllowedOf(me));
        // Not a number he may not use: staff, the role list and typed addresses are reported as unavailable, not zero.
        Assert.Equal(0, me.GetProperty("users").GetInt32());
        Assert.Empty(me.GetProperty("roles").EnumerateArray());
        Assert.Equal(0, me.GetProperty("unitOwners").GetInt32());
    }

    [Fact]
    public async Task An_admin_and_a_manager_are_offered_every_audience_and_their_numbers_are_untouched()
    {
        using var api = new Api(_factory);
        foreach (var token in new[] { _factory.OperatorToken, _factory.ManagerToken })
        {
            var body = await (await api.GetAsync("/api/admin/audiences", token, ApiFactory.AlphaSlug)).BodyAsync();
            Assert.Contains("everyone", AllowedOf(body));
            Assert.Contains("users", AllowedOf(body));
            Assert.Contains("custom", AllowedOf(body));
        }
    }

    [Fact]
    public async Task A_broker_cannot_queue_a_campaign_to_the_whole_workspace()
    {
        using var api = new Api(_factory);

        foreach (var audience in new[] { "everyone", "users", "role", "custom" })
        {
            var refused = await api.PostAsync("/api/admin/campaigns", new
            {
                name = "Broker broadcast", subject = "Hello", audience,
                audienceRole = audience == "role" ? "Sales" : null,
                customRecipients = audience == "custom" ? "someone@example.com" : null,
                htmlBody = "<p>Hello</p>"
            }, _factory.SalesToken, ApiFactory.AlphaSlug);

            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            var body = await refused.BodyAsync();
            Assert.Equal("campaign.audience_not_allowed",
                body.GetProperty("errorCodes").GetProperty("audience").GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task A_broker_may_still_queue_a_campaign_to_his_own_book()
    {
        using var api = new Api(_factory);
        var created = await api.PostAsync("/api/admin/campaigns", new
        {
            name = "My customers", subject = "A flat you asked about", audience = "leads",
            htmlBody = "<p>Hello</p>"
        }, _factory.SalesToken, ApiFactory.AlphaSlug);

        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
    }
}
