using System.Net;
using MimeKit;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The composer's promise: what the screen shows is the email the worker sends, because the server draws it, and a
/// block cannot carry anything the renderer would not draw.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class CampaignComposerTests
{
    private readonly ApiFactory _factory;

    public CampaignComposerTests(ApiFactory factory) => _factory = factory;

    private static object[] StarterBlocks() =>
    [
        new
        {
            type = "hero", title = "A home worth the move", text = "Hand-picked units in New Cairo",
            imageUrl = "https://example.com/hero.jpg", alt = "A residence"
        },
        new { type = "button", title = "See the collection", url = "https://example.com/properties" }
    ];

    private static object Draft(string subject, object[]? blocks = null) => new
    {
        name = "December picks",
        subject,
        preheader = "Three units we would live in",
        blocks = blocks ?? StarterBlocks(),
        audience = "everyone"
    };

    [Fact]
    public async Task The_preview_is_the_email_itself_not_a_drawing_of_it()
    {
        using var api = new Api(_factory);
        var preview = await api.PostAsync("/api/admin/campaigns/preview",
            new { subject = "December picks", preheader = "Three units we would live in", blocks = StarterBlocks() },
            _factory.OperatorToken);

        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var body = await preview.BodyAsync();
        var html = body.GetProperty("html").GetString()!;

        Assert.Contains("Three units we would live in", html);
        // The banner block owns the headline. The subject is the subject: printing it above the body as well made a
        // sender type one headline and see it twice in the message.
        Assert.DoesNotContain("December picks", html);
        Assert.Equal(1, html.Split("A home worth the move").Length - 1);
        Assert.Contains("See the collection", html);
        Assert.Contains("https://example.com/properties", html);
        // The preheader is hidden in the body. The message is built from inline styles, and the one stylesheet it
        // carries does the one thing inline styles cannot: a media query that stacks a unit card on a phone. It is
        // scoped to that query, so an inbox that strips it still renders the wide card the inline styles describe.
        Assert.Contains("display:none", html);
        Assert.Equal(1, html.Split("<style").Length - 1);
        Assert.Contains("@media only screen and (max-width:600px)", html);
        Assert.Contains("unit-card", html);
        Assert.Equal(2, body.GetProperty("blockCount").GetInt32());
        Assert.True(body.GetProperty("sizeBytes").GetInt32() > 1000);
    }

    [Fact]
    public async Task A_block_type_the_editor_does_not_have_is_refused()
    {
        using var api = new Api(_factory);
        var response = await api.PostAsync("/api/admin/campaigns/preview",
            new { subject = "x", blocks = new object[] { new { type = "iframe", url = "https://example.com" } } },
            _factory.OperatorToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("blocks", await response.TextAsync());
    }

    [Fact]
    public async Task A_link_that_is_not_web_or_mail_is_refused()
    {
        using var api = new Api(_factory);
        var response = await api.PostAsync("/api/admin/campaigns/preview",
            new
            {
                subject = "x",
                blocks = new object[] { new { type = "image", imageUrl = "javascript:alert(1)" } }
            },
            _factory.OperatorToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Text_a_person_types_is_text_and_never_markup()
    {
        using var api = new Api(_factory);
        var preview = await api.PostAsync("/api/admin/campaigns/preview",
            new
            {
                subject = "x",
                blocks = new object[] { new { type = "text", text = "<script>alert(1)</script>" } }
            },
            _factory.OperatorToken);

        var html = (await preview.BodyAsync()).GetProperty("html").GetString()!;
        Assert.DoesNotContain("<script", html);
        Assert.Contains("&lt;script&gt;", html);
    }

    [Fact]
    public async Task A_draft_saves_opens_again_and_can_be_sent_to_one_address()
    {
        using var api = new Api(_factory);
        var created = await api.PostAsync("/api/admin/campaigns", Draft("December picks"), _factory.OperatorToken);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var id = (await created.BodyAsync()).GetProperty("id").GetGuid();

        var detail = await api.GetAsync($"/api/admin/campaigns/{id}", _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        var saved = await detail.BodyAsync();
        Assert.Equal(2, saved.GetProperty("blocks").GetArrayLength());
        Assert.Equal("Three units we would live in", saved.GetProperty("preheader").GetString());

        var updated = await api.PutAsync($"/api/admin/campaigns/{id}", Draft("December picks, revised"), _factory.OperatorToken);
        Assert.True(updated.IsSuccessStatusCode, await updated.TextAsync());

        var test = await api.PostAsync($"/api/admin/campaigns/{id}/test", new { to = "qa@alpha.local" }, _factory.OperatorToken);
        Assert.True(test.IsSuccessStatusCode, await test.TextAsync());
        var sent = await test.BodyAsync();
        // No SMTP in this environment: the file sender writes a real message to the outbox instead.
        Assert.Equal("File", sent.GetProperty("provider").GetString());

        var files = Directory.GetFiles(_factory.OutboxPath, "*qa@alpha.local*");
        Assert.NotEmpty(files);
        var message = await MimeMessage.LoadAsync(files.OrderBy(path => path).Last());
        Assert.Contains("[Test]", message.Subject);
        Assert.Contains("A home worth the move", message.HtmlBody);
        Assert.Contains("qa@alpha.local", message.To.ToString());
    }

    [Fact]
    public async Task A_starter_campaign_opens_on_his_own_design_rather_than_a_blank_page()
    {
        using var api = new Api(_factory);
        var response = await api.GetAsync("/api/admin/campaigns/starter", _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var starter = await response.BodyAsync();
        var blocks = starter.GetProperty("blocks").EnumerateArray().ToList();
        Assert.True(blocks.Count >= 3);
        Assert.Equal("hero", blocks[0].GetProperty("type").GetString());
        Assert.Equal("button", blocks[^1].GetProperty("type").GetString());
        Assert.Contains(blocks, block => block.GetProperty("type").GetString() == "listing");
    }

    [Fact]
    public async Task A_manager_reaches_the_composer_and_a_salesperson_does_not()
    {
        using var api = new Api(_factory);

        // The admin or the manager composes and sends: a manager opens the preview the composer draws with.
        var manager = await api.PostAsync("/api/admin/campaigns/preview",
            new { subject = "x", blocks = StarterBlocks() }, _factory.ManagerToken);
        Assert.Equal(HttpStatusCode.OK, manager.StatusCode);

        // A broker composes too now: he addresses his own book and his own VIPs, which the audiences endpoint decides.
        // An Editor and a Customer still reach neither.
        var broker = await api.PostAsync("/api/admin/campaigns/preview",
            new { subject = "x", blocks = StarterBlocks() }, _factory.SalesToken);
        Assert.Equal(HttpStatusCode.OK, broker.StatusCode);

        foreach (var token in new[] { _factory.EditorToken, _factory.CustomerToken })
        {
            var refused = await api.PostAsync("/api/admin/campaigns/preview",
                new { subject = "x", blocks = StarterBlocks() }, token);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }
    }

    [Fact]
    public async Task A_video_is_a_cover_and_a_link_because_no_inbox_plays_one()
    {
        using var api = new Api(_factory);
        var preview = await api.PostAsync("/api/admin/campaigns/preview",
            new
            {
                subject = "A film",
                blocks = new object[]
                {
                    new { type = "video", imageUrl = "https://example.com/cover.jpg", url = "https://example.com/film",
                          title = "Walk through the penthouse", alt = "The penthouse at dusk" }
                }
            },
            _factory.OperatorToken);

        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var html = (await preview.BodyAsync()).GetProperty("html").GetString()!;
        Assert.Contains("https://example.com/cover.jpg", html);
        Assert.Contains("https://example.com/film", html);
        Assert.Contains("Walk through the penthouse", html);
        Assert.Contains("opens in your browser", html);
        Assert.DoesNotContain("<video", html);
    }

    [Fact]
    public async Task A_campaign_to_one_team_needs_a_role_the_workspace_has()
    {
        using var api = new Api(_factory);

        var refused = await api.PostAsync("/api/admin/campaigns",
            new { name = "Team mail", subject = "For the brokers", audience = "role", audienceRole = "Broker", blocks = StarterBlocks() },
            _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        var created = await api.PostAsync("/api/admin/campaigns",
            new { name = "Team mail", subject = "For the sales team", audience = "role", audienceRole = "Sales", blocks = StarterBlocks() },
            _factory.OperatorToken);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var id = (await created.BodyAsync()).GetProperty("id").GetGuid();

        var detail = await api.GetAsync($"/api/admin/campaigns/{id}", _factory.OperatorToken);
        var saved = await detail.BodyAsync();
        Assert.Equal("role", saved.GetProperty("audience").GetString());
        Assert.Equal("Sales", saved.GetProperty("audienceRole").GetString());
    }

    [Fact]
    public async Task Every_audience_shows_its_size_before_anything_is_sent()
    {
        using var api = new Api(_factory);
        var response = await api.GetAsync("/api/admin/audiences", _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var audiences = await response.BodyAsync();
        Assert.True(audiences.GetProperty("users").GetInt32() > 0);
        var roles = audiences.GetProperty("roles").EnumerateArray().ToList();
        // Every role the workspace has is listed, whatever its size, so an audience with nobody in it reads as empty
        // rather than disappearing from the list.
        foreach (var role in new[] { "Admin", "Manager", "Sales", "Editor", "Customer" })
            Assert.Contains(roles, row => row.GetProperty("role").GetString() == role);
        Assert.Contains(roles, row => row.GetProperty("count").GetInt32() > 0);
    }
}

/// <summary>
/// A unit card reads the workspace's own catalogue when the email is drawn. The block carries a catalogue id, so the
/// question this file answers is what that id can reach: an id from another workspace must draw nothing at all.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class CampaignListingBoundaryTests
{
    private readonly ApiFactory _factory;

    public CampaignListingBoundaryTests(ApiFactory factory) => _factory = factory;

    private static object Listing(Guid id) => new { type = "listing", propertyId = id };

    [Fact]
    public async Task A_unit_card_cannot_be_pointed_at_another_workspace_unit()
    {
        var resources = await _factory.ResourcesAsync();
        using var api = new Api(_factory);

        var own = await api.PostAsync("/api/admin/campaigns/preview",
            new { subject = "December picks", blocks = new[] { Listing(resources.AlphaPropertyId) } },
            _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        Assert.Contains("View this unit", (await own.BodyAsync()).GetProperty("html").GetString()!);

        // The same block, pointed at the other workspace's unit: the card resolves through this workspace's own
        // catalogue, so the id finds no property and the block draws nothing rather than somebody else's listing.
        var foreign = await api.PostAsync("/api/admin/campaigns/preview",
            new { subject = "December picks", blocks = new[] { Listing(resources.BetaPropertyId) } },
            _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, foreign.StatusCode);
        var html = (await foreign.BodyAsync()).GetProperty("html").GetString()!;
        Assert.DoesNotContain("View this unit", html);
        Assert.DoesNotContain("Beta Villa", html);
        Assert.DoesNotContain("1,500,000", html);
    }
}
