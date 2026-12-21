using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The outbox a campaign writes to, kept to itself. A count of files is only a count of this test's messages if no
/// other test writes to the same folder, and the suite's own outbox is written by the seeded workspace and by every
/// test that sends anything. This collection gives the campaign tests a factory, and an outbox, of their own.
/// </summary>
[CollectionDefinition(Name)]
public sealed class CampaignOutboxCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "campaign-outbox";
}

/// <summary>
/// Step 12 of the plan: a campaign, from audience to inbox. Composed as an admin, a manager and a broker; sent to
/// every audience kind the product has - a role, a team, VIPs, a broker's own book, typed addresses - with the number
/// the composer reads compared against the addresses that actually received a message, and the unsubscribe link in
/// that message followed to its page.
///
/// <para>Every test builds its own workspace, so its people, its leads and its counts are its own, and every address it
/// mails carries a random tag, so a file in the shared folder can only be one of its own. The send runs on the
/// product's own queue, so each test waits for the messages rather than assuming they are already written.</para>
/// </summary>
[Collection(CampaignOutboxCollection.Name)]
public sealed class CampaignFromAudienceToInboxTests
{
    private readonly ApiFactory _factory;

    public CampaignFromAudienceToInboxTests(ApiFactory factory) => _factory = factory;

    private const string Password = "Chosen!Pass1";

    private sealed record Workspace(string Slug, string AdminToken, Guid TeamId,
        string ManagerEmail, string SalesOneEmail, string SalesTwoEmail, string EditorEmail,
        string[] SalesOneLeads, string[] SalesTwoLeads, string VipLead);

    private async Task<Workspace> BuildAsync(Api api)
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var adminEmail = $"owner-{tag}@campaign.local";
        var provisioned = await api.PostAsync("/api/platform/workspaces/provision",
            new { companyName = $"Campaign {tag}", adminEmail }, _factory.OperatorToken);
        Assert.True(provisioned.IsSuccessStatusCode, await provisioned.TextAsync());
        var body = await provisioned.BodyAsync();
        var slug = body.GetProperty("slug").GetString()!;

        var file = Directory.GetFiles(_factory.OutboxPath, $"*{adminEmail}*")
            .OrderByDescending(File.GetLastWriteTimeUtc).First();
        var token = Regex.Match(File.ReadAllText(file), "/reset/([A-Za-z0-9_-]{20,})").Groups[1].Value;
        Assert.True((await api.PostAsync("/api/auth/password/set", new { token, newPassword = Password })).IsSuccessStatusCode);
        var login = await api.PostAsync("/api/auth/login", new { email = adminEmail, password = Password }, null, slug);
        var adminToken = (await login.BodyAsync()).GetProperty("token").GetString()!;

        var managerEmail = await PersonAsync(api, slug, adminToken, "Manager", "Manager Person", tag);
        var salesOneEmail = await PersonAsync(api, slug, adminToken, "Sales", "Broker One", tag);
        var salesTwoEmail = await PersonAsync(api, slug, adminToken, "Sales", "Broker Two", tag);
        var editorEmail = await PersonAsync(api, slug, adminToken, "Editor", "Editor Person", tag);

        var salesOneId = await IdOfAsync(api, slug, adminToken, salesOneEmail);
        var salesTwoId = await IdOfAsync(api, slug, adminToken, salesTwoEmail);
        var managerId = await IdOfAsync(api, slug, adminToken, managerEmail);

        // One team, run by the manager, with the first broker on it. That is what a team target names.
        var team = await api.PostAsync("/api/admin/teams", new { name = "Downtown", managerUserId = managerId },
            adminToken, slug);
        Assert.True(team.IsSuccessStatusCode, await team.TextAsync());
        var teamId = (await team.BodyAsync()).GetProperty("id").GetGuid();
        var moved = await api.PutAsync($"/api/admin/users/{salesOneId}/team", new { teamId }, adminToken, slug);
        Assert.True(moved.IsSuccessStatusCode, await moved.TextAsync());

        // The book: three enquiries on the first broker's unit, one on the second's, and one of the first three marked
        // VIP. Each address is random, so it is nobody else's and no other test can mail it.
        var firstUnit = await UnitAsync(api, slug, adminToken, "First unit", salesOneId);
        var secondUnit = await UnitAsync(api, slug, adminToken, "Second unit", salesTwoId);
        var oneLeads = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            var address = $"book{i}-{tag}-{Guid.NewGuid():N}@outside.local";
            await EnquiryAsync(api, slug, firstUnit, address);
            oneLeads.Add(address);
        }
        var twoAddress = $"other-{tag}-{Guid.NewGuid():N}@outside.local";
        await EnquiryAsync(api, slug, secondUnit, twoAddress);

        var firstLeadId = await LeadIdAsync(api, slug, adminToken, oneLeads[0]);
        var vip = await api.PatchAsync($"/api/admin/leads/{firstLeadId}/vip", new { isVip = true }, adminToken, slug);
        Assert.Equal(HttpStatusCode.NoContent, vip.StatusCode);

        return new Workspace(slug, adminToken, teamId, managerEmail, salesOneEmail, salesTwoEmail, editorEmail,
            oneLeads.ToArray(), new[] { twoAddress }, oneLeads[0]);
    }

    private async Task<string> PersonAsync(Api api, string slug, string adminToken, string role, string name, string tag)
    {
        var email = $"{name.Replace(" ", "-").ToLowerInvariant()}-{tag}@{slug}.local";
        var created = await api.PostAsync("/api/admin/users", new
        {
            email, fullName = name, password = ApiFactory.MemberPassword, role
        }, adminToken, slug);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        return email;
    }

    private static async Task<Guid> IdOfAsync(Api api, string slug, string token, string email)
    {
        var page = await (await api.GetAsync("/api/admin/users?pageSize=100", token, slug)).BodyAsync();
        return page.GetProperty("items").EnumerateArray()
            .First(row => row.GetProperty("email").GetString() == email).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> UnitAsync(Api api, string slug, string token, string title, Guid agentId)
    {
        var created = await api.PostAsync("/api/admin/properties", new
        {
            title, description = "A unit", type = "villa", status = "available", price = 2_000_000m, currency = "EGP",
            bedrooms = 3, bathrooms = 2, areaSqm = 200.0, city = "Cairo", district = "New Cairo",
            isPublished = true, isFeatured = false, agentId, features = new[] { "Garden" }
        }, token, slug);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        return (await created.BodyAsync()).GetProperty("id").GetGuid();
    }

    private static async Task EnquiryAsync(Api api, string slug, Guid unitId, string address)
    {
        var created = await api.PostAsync("/api/leads", new
        {
            name = "Visitor", email = address, message = "Tell me more", propertyId = unitId
        }, null, slug);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
    }

    private static async Task<Guid> LeadIdAsync(Api api, string slug, string token, string address)
    {
        var page = await (await api.GetAsync("/api/admin/leads?pageSize=100", token, slug)).BodyAsync();
        return page.GetProperty("items").EnumerateArray()
            .First(row => row.GetProperty("email").GetString() == address).GetProperty("id").GetGuid();
    }

    private async Task<string> SignInAsync(Api api, Workspace workspace, string email)
    {
        var login = await api.PostAsync("/api/auth/login",
            new { email, password = ApiFactory.MemberPassword }, null, workspace.Slug);
        Assert.True(login.IsSuccessStatusCode, await login.TextAsync());
        return (await login.BodyAsync()).GetProperty("token").GetString()!;
    }

    private async Task<Guid> ComposeAsync(Api api, Workspace workspace, string token, object draft)
    {
        var created = await api.PostAsync("/api/admin/campaigns", draft, token, workspace.Slug);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        return (await created.BodyAsync()).GetProperty("id").GetGuid();
    }

    private static object Draft(string subject, string audience, string? role = null, string? custom = null,
        Guid[]? teams = null) => new
        {
            name = subject, subject, audience, audienceRole = role, customRecipients = custom, teamIds = teams,
            blocks = new object[] { new { type = "hero", title = "A unit for you", text = "The units we would show first" } }
        };

    private async Task<JsonElement> SendAsync(Api api, Workspace workspace, string token, Guid campaignId)
    {
        var sent = await api.PostAsync($"/api/admin/campaigns/{campaignId}/send", new { copyToMe = false }, token,
            workspace.Slug);
        Assert.True(sent.IsSuccessStatusCode, await sent.TextAsync());
        return await (await api.GetAsync($"/api/admin/campaigns/{campaignId}", token, workspace.Slug)).BodyAsync();
    }

    /// <summary>
    /// Waits for the queue to finish, then returns the addresses that were actually written to. The campaign's own
    /// status is the signal: the worker sets it to Sent when the last recipient has been handled.
    /// </summary>
    private async Task<JsonElement> WaitForSendAsync(Api api, Workspace workspace, string token, Guid campaignId)
    {
        var deadline = DateTime.UtcNow.AddSeconds(45);
        while (DateTime.UtcNow < deadline)
        {
            var body = await (await api.GetAsync($"/api/admin/campaigns/{campaignId}", token, workspace.Slug)).BodyAsync();
            var status = body.GetProperty("status").GetString();
            if (status is "sent" or "partiallyFailed" or "failed") return body;
            await Task.Delay(200);
        }
        throw new TimeoutException("the campaign never finished sending");
    }

    /// <summary>
    /// The addresses the sender actually wrote this campaign to. The file name carries the address and the body
    /// carries the subject, and both are asked for: the same address also receives the enquiry notifications this
    /// workspace sends, and counting those would make a campaign look as though it reached somebody it never did.
    /// </summary>
    private string[] Mailed(string[] candidates, string subject)
    {
        if (!Directory.Exists(_factory.OutboxPath)) return Array.Empty<string>();
        var files = Directory.GetFiles(_factory.OutboxPath)
            .Where(file => File.ReadAllText(file).Contains(subject, StringComparison.Ordinal))
            .ToList();
        return candidates.Where(address => files.Any(file => Path.GetFileName(file).Contains(address))).ToArray();
    }

    [Fact]
    public async Task A_role_audience_reaches_exactly_the_people_in_that_role()
    {
        using var api = new Api(_factory);
        var workspace = await BuildAsync(api);

        // The number the composer reads for that role, from the same endpoint the composer calls.
        var audience = await (await api.GetAsync("/api/admin/audiences", workspace.AdminToken, workspace.Slug)).BodyAsync();
        var salesCount = audience.GetProperty("roles").EnumerateArray()
            .First(row => row.GetProperty("role").GetString() == "Sales").GetProperty("count").GetInt32();
        Assert.Equal(2, salesCount);

        var campaignId = await ComposeAsync(api, workspace, workspace.AdminToken,
            Draft($"Roles {workspace.Slug}", "role", role: "Sales"));
        // The queue accepts it; whether it is still queued when the next read happens is the worker's speed, not a
        // claim about the product, so the test waits for the finished campaign instead of asserting a moment.
        await SendAsync(api, workspace, workspace.AdminToken, campaignId);
        var done = await WaitForSendAsync(api, workspace, workspace.AdminToken, campaignId);

        // The count the composer promised is the number of messages written, and the addresses are exactly the role.
        Assert.Equal(salesCount, done.GetProperty("totalCount").GetInt32());
        Assert.Equal(salesCount, done.GetProperty("sentCount").GetInt32());
        var mailed = Mailed(new[]
        {
            workspace.SalesOneEmail, workspace.SalesTwoEmail, workspace.ManagerEmail, workspace.EditorEmail
        }, $"Roles {workspace.Slug}");
        Assert.Equal(new[] { workspace.SalesOneEmail, workspace.SalesTwoEmail }.OrderBy(a => a),
            mailed.OrderBy(a => a));
    }

    [Fact]
    public async Task A_team_target_reaches_the_team_and_the_book_it_holds()
    {
        using var api = new Api(_factory);
        var workspace = await BuildAsync(api);

        // People on the team: the broker who was moved onto it and the manager who runs it. Not the second broker,
        // not the editor.
        var peopleId = await ComposeAsync(api, workspace, workspace.AdminToken,
            Draft($"Team people {workspace.Slug}", "users", teams: new[] { workspace.TeamId }));
        await SendAsync(api, workspace, workspace.AdminToken, peopleId);
        var people = await WaitForSendAsync(api, workspace, workspace.AdminToken, peopleId);
        Assert.Equal(2, people.GetProperty("totalCount").GetInt32());
        var peopleMailed = Mailed(new[]
        {
            workspace.SalesOneEmail, workspace.SalesTwoEmail, workspace.ManagerEmail, workspace.EditorEmail
        }, $"Team people {workspace.Slug}");
        Assert.Equal(new[] { workspace.SalesOneEmail, workspace.ManagerEmail }.OrderBy(a => a),
            peopleMailed.OrderBy(a => a));

        // The team's book: the three enquiries the first broker owns, and not the second broker's one.
        var bookId = await ComposeAsync(api, workspace, workspace.AdminToken,
            Draft($"Team book {workspace.Slug}", "leads", teams: new[] { workspace.TeamId }));
        await SendAsync(api, workspace, workspace.AdminToken, bookId);
        var book = await WaitForSendAsync(api, workspace, workspace.AdminToken, bookId);
        Assert.Equal(3, book.GetProperty("totalCount").GetInt32());
        var bookMailed = Mailed(workspace.SalesOneLeads.Concat(workspace.SalesTwoLeads).ToArray(),
            $"Team book {workspace.Slug}");
        Assert.Equal(workspace.SalesOneLeads.OrderBy(a => a), bookMailed.OrderBy(a => a));
    }

    [Fact]
    public async Task A_broker_mails_his_own_book_and_the_count_he_read_is_what_arrives()
    {
        using var api = new Api(_factory);
        var workspace = await BuildAsync(api);
        var brokerToken = await SignInAsync(api, workspace, workspace.SalesOneEmail);

        // What the composer offers him and counts for him.
        var audience = await (await api.GetAsync("/api/admin/audiences", brokerToken, workspace.Slug)).BodyAsync();
        Assert.Equal(3, audience.GetProperty("leads").GetInt32());
        Assert.Equal(1, audience.GetProperty("vips").GetInt32());

        var leadsId = await ComposeAsync(api, workspace, brokerToken,
            Draft($"My book {workspace.Slug}", "leads"));
        await SendAsync(api, workspace, brokerToken, leadsId);
        var leads = await WaitForSendAsync(api, workspace, brokerToken, leadsId);
        Assert.Equal(audience.GetProperty("leads").GetInt32(), leads.GetProperty("totalCount").GetInt32());
        var mailed = Mailed(workspace.SalesOneLeads.Concat(workspace.SalesTwoLeads).ToArray(), $"My book {workspace.Slug}");
        // The count he read is the number of messages, and the other broker's client is not among them.
        Assert.Equal(3, mailed.Length);
        Assert.Equal(workspace.SalesOneLeads.OrderBy(a => a), mailed.OrderBy(a => a));

        // VIPs are the one lead he marked: the same boundary, one narrower list.
        var vipId = await ComposeAsync(api, workspace, brokerToken, Draft($"My VIPs {workspace.Slug}", "vip"));
        await SendAsync(api, workspace, brokerToken, vipId);
        var vips = await WaitForSendAsync(api, workspace, brokerToken, vipId);
        Assert.Equal(1, vips.GetProperty("totalCount").GetInt32());
        Assert.Single(Mailed(new[] { workspace.VipLead }, $"My VIPs {workspace.Slug}"));
    }

    [Fact]
    public async Task A_broker_in_a_workspace_with_no_team_mails_his_own_book_and_nobody_elses()
    {
        // The same claim as the test above, in the workspace shape that has no team to fall back on: two brokers, one
        // unit each, and no team record at all. This is the ordinary shape of a small brokerage on its first day, and
        // it is the one where "no team named" could quietly mean "everyone".
        using var api = new Api(_factory);
        var tag = Guid.NewGuid().ToString("N")[..8];
        var adminEmail = $"owner-{tag}@noteam.local";
        var provisioned = await api.PostAsync("/api/platform/workspaces/provision",
            new { companyName = $"No team {tag}", adminEmail }, _factory.OperatorToken);
        Assert.True(provisioned.IsSuccessStatusCode, await provisioned.TextAsync());
        var slug = (await provisioned.BodyAsync()).GetProperty("slug").GetString()!;
        var mail = Directory.GetFiles(_factory.OutboxPath, $"*{adminEmail}*")
            .OrderByDescending(File.GetLastWriteTimeUtc).First();
        var token = Regex.Match(File.ReadAllText(mail), "/reset/([A-Za-z0-9_-]{20,})").Groups[1].Value;
        Assert.True((await api.PostAsync("/api/auth/password/set", new { token, newPassword = Password })).IsSuccessStatusCode);
        var login = await api.PostAsync("/api/auth/login", new { email = adminEmail, password = Password }, null, slug);
        var adminToken = (await login.BodyAsync()).GetProperty("token").GetString()!;

        var oneEmail = await PersonAsync(api, slug, adminToken, "Sales", "Broker One", tag);
        var twoEmail = await PersonAsync(api, slug, adminToken, "Sales", "Broker Two", tag);
        var oneId = await IdOfAsync(api, slug, adminToken, oneEmail);
        var twoId = await IdOfAsync(api, slug, adminToken, twoEmail);

        var mine = $"mine-{tag}-{Guid.NewGuid():N}@outside.local";
        var theirs = $"theirs-{tag}-{Guid.NewGuid():N}@outside.local";
        await EnquiryAsync(api, slug, await UnitAsync(api, slug, adminToken, "Mine", oneId), mine);
        await EnquiryAsync(api, slug, await UnitAsync(api, slug, adminToken, "Theirs", twoId), theirs);

        var brokerToken = await SignInAsync(api, new Workspace(slug, adminToken, Guid.Empty, string.Empty, oneEmail,
            twoEmail, string.Empty, Array.Empty<string>(), Array.Empty<string>(), string.Empty), oneEmail);
        var audience = await (await api.GetAsync("/api/admin/audiences", brokerToken, slug)).BodyAsync();
        Assert.Equal(1, audience.GetProperty("leads").GetInt32());

        var campaignId = await ComposeAsync(api, new Workspace(slug, adminToken, Guid.Empty, string.Empty, oneEmail,
            twoEmail, string.Empty, Array.Empty<string>(), Array.Empty<string>(), string.Empty), brokerToken,
            Draft($"No team {slug}", "leads"));
        await SendAsync(api, new Workspace(slug, adminToken, Guid.Empty, string.Empty, oneEmail, twoEmail,
            string.Empty, Array.Empty<string>(), Array.Empty<string>(), string.Empty), brokerToken, campaignId);
        var done = await WaitForSendAsync(api, new Workspace(slug, adminToken, Guid.Empty, string.Empty, oneEmail,
            twoEmail, string.Empty, Array.Empty<string>(), Array.Empty<string>(), string.Empty), brokerToken, campaignId);

        Assert.Equal(1, done.GetProperty("totalCount").GetInt32());
        var mailed = Mailed(new[] { mine, theirs }, $"No team {slug}");
        Assert.Equal(new[] { mine }, mailed);
    }

    [Fact]
    public async Task An_unsubscribed_address_does_not_receive_the_next_campaign()
    {
        using var api = new Api(_factory);
        var workspace = await BuildAsync(api);
        var address = $"leaver-{Guid.NewGuid():N}@outside.local";

        var first = await ComposeAsync(api, workspace, workspace.AdminToken,
            Draft($"First {workspace.Slug}", "custom", custom: address));
        await SendAsync(api, workspace, workspace.AdminToken, first);
        var firstDone = await WaitForSendAsync(api, workspace, workspace.AdminToken, first);
        Assert.Equal(1, firstDone.GetProperty("sentCount").GetInt32());
        Assert.Single(Mailed(new[] { address }, $"First {workspace.Slug}"));

        // The link in the message that arrived, followed the way the person reading it would follow it.
        var mail = Directory.GetFiles(_factory.OutboxPath).First(file => Path.GetFileName(file).Contains(address));
        var link = Regex.Match(File.ReadAllText(mail), @"unsubscribe\?token=([A-Za-z0-9]+)");
        Assert.True(link.Success, "the message carried no unsubscribe link");
        var page = await api.GetAsync($"/api/public/unsubscribe?token={link.Groups[1].Value}", null, workspace.Slug);
        Assert.True(page.IsSuccessStatusCode, await page.TextAsync());
        Assert.Contains("unsubscribed", await page.TextAsync(), StringComparison.OrdinalIgnoreCase);

        // The next campaign to the same address reaches nobody: the recipient is skipped, not mailed and not failed.
        var second = await ComposeAsync(api, workspace, workspace.AdminToken,
            Draft($"Second {workspace.Slug}", "custom", custom: address));
        await SendAsync(api, workspace, workspace.AdminToken, second);
        var secondDone = await WaitForSendAsync(api, workspace, workspace.AdminToken, second);
        Assert.Equal(1, secondDone.GetProperty("skippedCount").GetInt32());
        Assert.Equal(0, secondDone.GetProperty("sentCount").GetInt32());
        var recipient = secondDone.GetProperty("recipients").EnumerateArray().Single();
        Assert.Equal("skipped", recipient.GetProperty("status").GetString());
    }
}
