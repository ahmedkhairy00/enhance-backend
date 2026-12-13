using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The VIP set is the admin's own mark, set one record at a time on a lead, a unit and a project. These tests answer
/// the two questions that mark raises: does the campaign audience follow it, and does ticking it leave the public
/// site alone.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class CampaignVipTests
{
    private readonly ApiFactory _factory;

    public CampaignVipTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task The_vip_audience_counts_only_the_leads_an_admin_marked()
    {
        using var api = new Api(_factory);
        var token = _factory.OperatorToken;

        var before = (await (await api.GetAsync("/api/admin/audiences", token)).BodyAsync()).GetProperty("vips").GetInt32();

        var submitted = await api.PostAsync("/api/leads",
            new { name = "VIP Visitor", email = $"vip-{Guid.NewGuid():N}@example.com", message = "hello" },
            slug: ApiFactory.AlphaSlug);
        Assert.True(submitted.IsSuccessStatusCode, await submitted.TextAsync());
        var leadId = (await submitted.BodyAsync()).GetProperty("id").GetGuid();

        // A new lead is not in the set: the mark is a decision, not something the system infers from a lead's history.
        var unmarked = (await (await api.GetAsync("/api/admin/audiences", token)).BodyAsync()).GetProperty("vips").GetInt32();
        Assert.Equal(before, unmarked);

        var marked = await api.PatchAsync($"/api/admin/leads/{leadId}/vip", new { isVip = true }, token);
        Assert.Equal(HttpStatusCode.NoContent, marked.StatusCode);

        var after = (await (await api.GetAsync("/api/admin/audiences", token)).BodyAsync()).GetProperty("vips").GetInt32();
        Assert.Equal(before + 1, after);

        var cleared = await api.PatchAsync($"/api/admin/leads/{leadId}/vip", new { isVip = false }, token);
        Assert.Equal(HttpStatusCode.NoContent, cleared.StatusCode);
        var clearedCount = (await (await api.GetAsync("/api/admin/audiences", token)).BodyAsync()).GetProperty("vips").GetInt32();
        Assert.Equal(before, clearedCount);
    }

    [Fact]
    public async Task A_vip_campaign_is_a_campaign_like_any_other_and_keeps_its_audience()
    {
        using var api = new Api(_factory);
        var created = await api.PostAsync("/api/admin/campaigns", new
        {
            name = "VIP picks", subject = "A few homes we would keep for you", audience = "vip",
            blocks = new object[]
            {
                new { type = "hero", title = "Kept for you", text = "The units we would show first" },
                new { type = "button", title = "See the collection", url = "https://example.com/properties" }
            }
        }, _factory.OperatorToken);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var id = (await created.BodyAsync()).GetProperty("id").GetGuid();

        var detail = await (await api.GetAsync($"/api/admin/campaigns/{id}", _factory.OperatorToken)).BodyAsync();
        Assert.Equal("vip", detail.GetProperty("audience").GetString());
    }

    [Fact]
    public async Task A_project_block_draws_the_project_it_points_at()
    {
        using var api = new Api(_factory);
        var name = $"Vip Towers {Guid.NewGuid():N}";
        var project = await api.PostAsync("/api/admin/projects", new
        {
            name, description = "Two towers over the park", city = "Cairo", district = "New Cairo", isPublished = true
        }, _factory.OperatorToken);
        Assert.True(project.IsSuccessStatusCode, await project.TextAsync());
        var projectId = (await project.BodyAsync()).GetProperty("id").GetGuid();

        var preview = await api.PostAsync("/api/admin/campaigns/preview", new
        {
            subject = "Three projects", preheader = "New this month",
            blocks = new object[] { new { type = "project", projectId } }
        }, _factory.OperatorToken);
        Assert.True(preview.IsSuccessStatusCode, await preview.TextAsync());
        var html = (await preview.BodyAsync()).GetProperty("html").GetString()!;
        Assert.Contains(name, html);
    }

    [Fact]
    public async Task Marking_a_unit_vip_does_not_put_it_on_the_public_site()
    {
        using var api = new Api(_factory);
        var created = await api.PostAsync("/api/admin/properties", new
        {
            title = "Vip Listing", description = "kept back", price = 1_200_000m, bedrooms = 3, bathrooms = 2,
            areaSqm = 140.0, city = "Cairo", district = "New Cairo", isPublished = true, isFeatured = false
        }, _factory.OperatorToken);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var id = (await created.BodyAsync()).GetProperty("id").GetGuid();

        var marked = await api.PatchAsync($"/api/admin/properties/{id}/vip", new { isVip = true }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.NoContent, marked.StatusCode);

        var row = await (await api.GetAsync($"/api/admin/properties/{id}", _factory.OperatorToken)).BodyAsync();
        Assert.True(row.GetProperty("isVip").GetBoolean());
        // IsFeatured is what the public home page reads; the VIP mark must not move it.
        Assert.False(row.GetProperty("isFeatured").GetBoolean());
    }
}

/// <summary>
/// "Send me a copy": the same email, to the person who pressed send. It is a copy and not a recipient, so the test
/// checks both halves - the copy lands, and the audience is exactly what it was before.
/// </summary>
/// <summary>
/// The copy-to-sender tests read the files the sender wrote, so they get a factory of their own: an outbox nobody
/// else writes to. Sharing the suite's outbox made these tests read whichever file happened to be newest, which is
/// the filesystem's clock rather than the campaign's copy, and they went red the day another test sent a message to
/// the same address.
/// </summary>
[CollectionDefinition(Name)]
public sealed class OwnOutboxCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "own-outbox";
}

[Collection(OwnOutboxCollection.Name)]
public sealed class CampaignCopyToSenderTests
{
    private readonly ApiFactory _factory;

    public CampaignCopyToSenderTests(ApiFactory factory) => _factory = factory;

    private static string[] CopiesFor(string outbox, string address) =>
        Directory.Exists(outbox) ? Directory.GetFiles(outbox, $"*{address}*") : [];

    [Fact]
    public async Task A_copy_goes_to_the_sender_and_the_audience_does_not_grow()
    {
        using var api = new Api(_factory);
        var token = _factory.OperatorToken;

        var created = await api.PostAsync("/api/admin/campaigns", new
        {
            name = "Copy check", subject = "A copy of this one", audience = "everyone",
            blocks = new object[] { new { type = "hero", title = "Kept for you", text = "The units we would show first" } }
        }, token);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var id = (await created.BodyAsync()).GetProperty("id").GetGuid();

        var before = (await (await api.GetAsync($"/api/admin/audiences", token)).BodyAsync());
        var leadsBefore = before.GetProperty("leads").GetInt32();

        // The outbox belongs to this class's own factory, so the only files in it are the ones these tests sent.
        var sent = await api.PostAsync($"/api/admin/campaigns/{id}/send", new { copyToMe = true }, token);
        Assert.True(sent.IsSuccessStatusCode, await sent.TextAsync());
        var body = await sent.BodyAsync();
        Assert.Equal(ApiFactory.AdminEmail, body.GetProperty("copyTo").GetString());

        var copies = CopiesFor(_factory.OutboxPath, ApiFactory.AdminEmail).ToList();
        Assert.NotEmpty(copies);
        Assert.Contains(copies, file => File.ReadAllText(file).Contains("A copy of this one"));

        // The copy is not a recipient: no lead was created for him and the group he would be in did not move.
        var after = await (await api.GetAsync($"/api/admin/audiences", token)).BodyAsync();
        Assert.Equal(leadsBefore, after.GetProperty("leads").GetInt32());
    }

    [Fact]
    public async Task No_copy_goes_out_when_the_tick_is_off()
    {
        using var api = new Api(_factory);
        var token = _factory.OperatorToken;

        var created = await api.PostAsync("/api/admin/campaigns", new
        {
            name = "No copy", subject = "No copy of this one", audience = "everyone",
            blocks = new object[] { new { type = "hero", title = "Kept for you", text = "The units we would show first" } }
        }, token);
        var id = (await created.BodyAsync()).GetProperty("id").GetGuid();

        var sent = await api.PostAsync($"/api/admin/campaigns/{id}/send", new { copyToMe = false }, token);
        Assert.True(sent.IsSuccessStatusCode, await sent.TextAsync());
        // He is in the "everyone" audience, so the campaign itself may reach his address through the worker; what the
        // tick decides is whether a copy is sent at the moment he presses send, and that is what this reads.
        var body = await sent.BodyAsync();
        Assert.False(body.TryGetProperty("copyTo", out var copyTo) && copyTo.ValueKind != System.Text.Json.JsonValueKind.Null);
    }
}
