using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The dashboard answers every role that can open the back office, and the numbers inside it are scoped: the
/// workspace for an admin or a manager, the caller's own book for a salesperson or an editor.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class DashboardAndScopingTests
{
    private readonly ApiFactory _factory;

    public DashboardAndScopingTests(ApiFactory factory) => _factory = factory;

    private async Task<string> PersonAsync(Api api, string role)
    {
        // A workspace has one Admin, its owner: the suite's operator is already that person.
        if (role == "Admin") return _factory.OperatorToken;
        var email = $"dash-{role.ToLowerInvariant()}-{Guid.NewGuid():N}@alpha.local";
        var created = await api.PostAsync("/api/admin/users",
            new { email, fullName = "Dash Person", password = ApiFactory.MemberPassword, role }, _factory.OperatorToken);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var login = await (await api.PostAsync("/api/auth/login", new { email, password = ApiFactory.MemberPassword })).BodyAsync();
        return login.GetProperty("token").GetString()!;
    }

    [Theory]
    [InlineData("Admin", "workspace")]
    [InlineData("Manager", "workspace")]
    [InlineData("Sales", "mine")]
    [InlineData("Editor", "mine")]
    public async Task Every_back_office_role_reads_the_dashboard_with_its_own_scope(string role, string scope)
    {
        using var api = new Api(_factory);
        var token = await PersonAsync(api, role);

        var overview = await api.GetAsync("/api/admin/overview", token, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, overview.StatusCode);
        Assert.Equal(scope, (await overview.BodyAsync()).GetProperty("scope").GetString());

        // The team's report set is a Manager's read; everybody else reads their own book on the broker route.
        var teamReport = await api.GetAsync("/api/admin/reports", token, ApiFactory.AlphaSlug);
        if (scope == "workspace")
        {
            Assert.Equal(HttpStatusCode.OK, teamReport.StatusCode);
            Assert.Equal(scope, (await teamReport.BodyAsync()).GetProperty("scope").GetString());
        }
        else
        {
            Assert.Equal(HttpStatusCode.Forbidden, teamReport.StatusCode);
        }

        // The broker route scopes by the caller's role, not by the route: a broker reads their own book there, and a
        // manager or an admin reads the aggregate, which is the same set the team route gives them.
        var mine = await api.GetAsync("/api/admin/reports/mine", token, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, mine.StatusCode);
        Assert.Equal(scope, (await mine.BodyAsync()).GetProperty("scope").GetString());
    }

    [Fact]
    public async Task A_salesperson_sees_their_own_figures_and_not_the_teams()
    {
        using var api = new Api(_factory);
        var salesId = (await (await api.GetAsync("/api/auth/me", _factory.SalesToken)).BodyAsync()).GetProperty("id").GetGuid();

        var mine = await api.PostAsync("/api/admin/properties", new
        {
            title = "Sales Own Listing", price = 900_000m, bedrooms = 2, bathrooms = 1, areaSqm = 120.0,
            city = "Cairo", district = "New Cairo", isPublished = true, isFeatured = false, agentId = salesId
        }, _factory.OperatorToken);
        Assert.True(mine.IsSuccessStatusCode, await mine.TextAsync());

        var overview = await (await api.GetAsync("/api/admin/overview", _factory.SalesToken, ApiFactory.AlphaSlug)).BodyAsync();
        Assert.Equal("mine", overview.GetProperty("scope").GetString());
        // The counts whose routes a salesperson may not read are absent, not zero: the board drew a refusal as a count
        // and told them their workspace held no units and no campaigns while they were looking at neither screen.
        Assert.True(overview.GetProperty("properties").GetInt32() >= 1, "the units are the salesperson's own book");
        Assert.Equal("mine", overview.GetProperty("propertiesScope").GetString());
        // The people list is not theirs to read and there is no smaller count of it to give them, so it is absent
        // rather than 0 - a 0 there reads as "this workspace has nobody in it".
        Assert.False(overview.TryGetProperty("users", out _), "a salesperson has no people count");
        // Campaigns are the salesperson's own to compose for their book, so that count is one they may read.
        Assert.True(overview.TryGetProperty("campaigns", out _), "a salesperson may compose campaigns for their own book");
        // The scoped figures say whose they are, which is what makes them readable.
        Assert.Equal("mine", overview.GetProperty("leadsScope").GetString());

        var adminView = await (await api.GetAsync("/api/admin/overview", _factory.OperatorToken, ApiFactory.AlphaSlug)).BodyAsync();
        Assert.Equal("workspace", adminView.GetProperty("scope").GetString());
        Assert.Equal("workspace", adminView.GetProperty("leadsScope").GetString());
        Assert.True(adminView.GetProperty("properties").GetInt32() >= 1, "the admin reads the workspace's units");
        Assert.True(adminView.GetProperty("leads").GetInt32() >= 1, "and the workspace's enquiries, the one just posted included");
    }

    [Fact]
    public async Task A_customer_cannot_open_the_dashboard()
    {
        using var api = new Api(_factory);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.GetAsync("/api/admin/overview", _factory.CustomerToken, ApiFactory.AlphaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.GetAsync("/api/admin/reports", _factory.CustomerToken, ApiFactory.AlphaSlug)).StatusCode);
    }

    [Fact]
    public async Task A_salesperson_sees_only_their_own_enquiries()
    {
        using var api = new Api(_factory);
        var salesId = (await (await api.GetAsync("/api/auth/me", _factory.SalesToken)).BodyAsync()).GetProperty("id").GetGuid();

        // An enquiry that belongs to somebody else: an admin assigns it to the manager, so it is a real row in the
        // same workspace with an owner who is not the caller.
        var managerId = (await (await api.GetAsync("/api/auth/me", _factory.ManagerToken)).BodyAsync()).GetProperty("id").GetGuid();
        var submitted = await api.PostAsync("/api/leads",
            new { name = "Somebody Elses Enquiry", email = $"else-{Guid.NewGuid():N}@alpha.local", message = "hello" },
            slug: ApiFactory.AlphaSlug);
        Assert.True(submitted.IsSuccessStatusCode, await submitted.TextAsync());
        var leadId = (await submitted.BodyAsync()).GetProperty("id").GetGuid();
        var assigned = await api.PutAsync($"/api/admin/leads/{leadId}/owner", new { ownerId = managerId }, _factory.OperatorToken);
        Assert.True(assigned.IsSuccessStatusCode, await assigned.TextAsync());

        var mine = await (await api.GetAsync("/api/admin/leads?pageSize=100", _factory.SalesToken, ApiFactory.AlphaSlug)).BodyAsync();
        var rows = mine.GetProperty("items").EnumerateArray().ToList();
        Assert.DoesNotContain(rows, l => l.GetProperty("id").GetGuid() == leadId);
        Assert.All(rows, l => Assert.Equal(salesId, l.GetProperty("ownerId").GetGuid()));

        var admin = await (await api.GetAsync("/api/admin/leads?pageSize=100", _factory.OperatorToken, ApiFactory.AlphaSlug)).BodyAsync();
        Assert.Contains(admin.GetProperty("items").EnumerateArray(), l => l.GetProperty("id").GetGuid() == leadId);

        Assert.Equal(HttpStatusCode.NotFound,
            (await api.PatchAsync($"/api/admin/leads/{leadId}/status", new { status = "contacted" },
                _factory.SalesToken, ApiFactory.AlphaSlug)).StatusCode);
    }
}
