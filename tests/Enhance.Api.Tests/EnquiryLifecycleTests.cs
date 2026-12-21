using System.Net;
using System.Text.Json;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Step 11 of the plan: the enquiry, from visitor to closed. A visitor's enquiry lands on the advisor the unit names,
/// a manager hands it to somebody by hand, it moves through every status and back, and after each change the figures
/// the console reads are asked for again and compared with the rows the test itself owns.
///
/// <para>The workspace is this class's own, provisioned through the operator's door, so the numbers are exact: two
/// enquiries, one closed, one reopened, and no row from another test can move any of them. The figures are asserted
/// against the database by id, not against a paged list that another workspace's rows could reorder.</para>
///
/// <para>Not measured here, and named rather than skipped: the least-loaded rotation and the team ladder (broker, then
/// manager, then owner), which need teams to be built first, and the "no reload" half of the figure claim, which is a
/// browser property and belongs to the harness.</para>
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class EnquiryLifecycleTests
{
    private readonly ApiFactory _factory;

    public EnquiryLifecycleTests(ApiFactory factory) => _factory = factory;

    private sealed record Workspace(Guid Id, string Slug, string AdminToken, Guid SalesOneId, Guid SalesTwoId,
        Guid PropertyOneId, Guid PropertyTwoId);

    private const string Password = "Chosen!Pass1";

    private async Task<Workspace> BuildAsync(Api api)
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var companyName = $"Lifecycle {tag}";
        var adminEmail = $"owner-{tag}@lifecycle.local";
        var provisioned = await api.PostAsync("/api/platform/workspaces/provision",
            new { companyName, adminEmail }, _factory.OperatorToken);
        Assert.True(provisioned.IsSuccessStatusCode, await provisioned.TextAsync());
        var body = await provisioned.BodyAsync();
        var workspaceId = body.GetProperty("workspaceId").GetGuid();
        var slug = body.GetProperty("slug").GetString()!;

        var file = Directory.GetFiles(_factory.OutboxPath, $"*{adminEmail}*")
            .OrderByDescending(File.GetLastWriteTimeUtc).First();
        var token = System.Text.RegularExpressions.Regex
            .Match(File.ReadAllText(file), "/reset/([A-Za-z0-9_-]{20,})").Groups[1].Value;
        var set = await api.PostAsync("/api/auth/password/set", new { token, newPassword = Password });
        Assert.True(set.IsSuccessStatusCode, await set.TextAsync());
        var login = await api.PostAsync("/api/auth/login", new { email = adminEmail, password = Password }, null, slug);
        Assert.True(login.IsSuccessStatusCode, await login.TextAsync());
        var adminToken = (await login.BodyAsync()).GetProperty("token").GetString()!;

        var salesOne = await PersonAsync(api, workspaceId, slug, adminToken, "Sales", "Broker One");
        var salesTwo = await PersonAsync(api, workspaceId, slug, adminToken, "Sales", "Broker Two");
        await PersonAsync(api, workspaceId, slug, adminToken, "Manager", "Manager Person");

        var propertyOne = await PropertyAsync(api, slug, adminToken, "Unit with an advisor", salesOne);
        var propertyTwo = await PropertyAsync(api, slug, adminToken, "Second unit", salesTwo);
        return new Workspace(workspaceId, slug, adminToken, salesOne, salesTwo, propertyOne, propertyTwo);
    }

    private async Task<Guid> PersonAsync(Api api, Guid tenantId, string slug, string adminToken, string role, string name)
    {
        var email = $"{name.Replace(" ", "-").ToLowerInvariant()}-{Guid.NewGuid():N}@{slug}.local";
        var created = await api.PostAsync("/api/admin/users", new
        {
            email, fullName = name, password = ApiFactory.MemberPassword, role
        }, adminToken, slug);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        return (await created.BodyAsync()).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> PropertyAsync(Api api, string slug, string token, string title, Guid agentId)
    {
        var created = await api.PostAsync("/api/admin/properties", new
        {
            title, description = "A unit", type = "villa", status = "available", price = 3_100_000m, currency = "EGP",
            bedrooms = 4, bathrooms = 3, areaSqm = 300.0, city = "Cairo", district = "New Cairo",
            isPublished = true, isFeatured = false, agentId, features = new[] { "Garden" }
        }, token, slug);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        return (await created.BodyAsync()).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> EnquiryAsync(Api api, Workspace workspace, Guid propertyId, string address)
    {
        var created = await api.PostAsync("/api/leads", new
        {
            name = "Visitor", email = address, message = "Is it still available?", propertyId
        }, null, workspace.Slug);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var body = await created.BodyAsync();
        Assert.False(body.TryGetProperty("duplicate", out var duplicate) && duplicate.GetBoolean(),
            "the enquiry was taken for a repeat of one already there");
        return body.GetProperty("id").GetGuid();
    }

    /// <summary>One row by id, straight from the database, so a figure is compared with the row and not with a list.</summary>
    private Lead Row(Guid id)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return db.Leads.IgnoreQueryFilters().AsNoTracking().Single(lead => lead.Id == id);
    }

    private static async Task<JsonElement> OverviewAsync(Api api, Workspace workspace) =>
        await (await api.GetAsync("/api/admin/overview", workspace.AdminToken, workspace.Slug)).BodyAsync();

    [Fact]
    public async Task An_enquiry_lands_on_the_units_advisor_and_walks_every_status_without_losing_its_owner()
    {
        using var api = new Api(_factory);
        var workspace = await BuildAsync(api);

        // The unit names an advisor, so the enquiry is theirs: the visitor asked for that person's unit.
        var first = await EnquiryAsync(api, workspace, workspace.PropertyOneId, $"one-{Guid.NewGuid():N}@outside.local");
        var firstRow = Row(first);
        Assert.Equal(workspace.SalesOneId, firstRow.OwnerId);
        Assert.Equal("Advisor on the property", firstRow.RoutingReason);
        Assert.Equal(LeadStatus.New, firstRow.Status);
        Assert.NotNull(firstRow.AssignedAt);

        // A second enquiry on the other unit goes to the other advisor, and neither is holding both.
        var second = await EnquiryAsync(api, workspace, workspace.PropertyTwoId, $"two-{Guid.NewGuid():N}@outside.local");
        Assert.Equal(workspace.SalesTwoId, Row(second).OwnerId);

        // The cards are asked for after each change, and each number is compared with the rows this test owns.
        var overview = await OverviewAsync(api, workspace);
        Assert.Equal(2, overview.GetProperty("leads").GetInt32());
        Assert.Equal(2, overview.GetProperty("newLeads").GetInt32());

        // Handing one over by hand records who had it before, and the owner moves.
        var assigned = await api.PutAsync($"/api/admin/leads/{first}/owner",
            new { ownerId = workspace.SalesTwoId, sawOwnerId = workspace.SalesOneId.ToString() },
            workspace.AdminToken, workspace.Slug);
        Assert.True(assigned.IsSuccessStatusCode, await assigned.TextAsync());
        var moved = await assigned.BodyAsync();
        Assert.Equal(workspace.SalesTwoId, moved.GetProperty("ownerId").GetGuid());
        Assert.Equal("Broker One", moved.GetProperty("previousOwnerName").GetString());
        Assert.Equal(workspace.SalesTwoId, Row(first).OwnerId);

        // Every status, in the order a deal goes, with the figures asked for again after each one.
        foreach (var (status, expectedClosed) in new[]
                 {
                     ("contacted", 0), ("qualified", 0), ("closed", 1)
                 })
        {
            var changed = await api.PatchAsync($"/api/admin/leads/{first}/status", new { status },
                workspace.AdminToken, workspace.Slug);
            Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
            // A status change never changes hands: the person who owns the work keeps it.
            Assert.Equal(workspace.SalesTwoId, Row(first).OwnerId);

            var cards = await OverviewAsync(api, workspace);
            Assert.Equal(2, cards.GetProperty("leads").GetInt32());
            // The second enquiry is still New through all of this, so the new count stays 1: closing one deal does
            // not move a figure that belongs to another.
            Assert.Equal(1, cards.GetProperty("newLeads").GetInt32());

            var reports = await (await api.GetAsync("/api/admin/reports", workspace.AdminToken, workspace.Slug)).BodyAsync();
            var closedInReport = reports.GetProperty("leadsByStatus").EnumerateArray()
                .Where(row => string.Equals(row.GetProperty("status").GetString(), "closed",
                    StringComparison.OrdinalIgnoreCase))
                .Select(row => row.GetProperty("count").GetInt32()).FirstOrDefault();
            Assert.Equal(expectedClosed, closedInReport);
        }

        // Closing stamps the date the work ended; reopening takes it back, and the row says so rather than reading
        // "contacted" while still carrying a closed date.
        var closedRow = Row(first);
        Assert.NotNull(closedRow.ClosedAt);
        Assert.Equal(workspace.SalesTwoId, closedRow.OwnerId);

        var reopened = await api.PatchAsync($"/api/admin/leads/{first}/status", new { status = "contacted" },
            workspace.AdminToken, workspace.Slug);
        Assert.Equal(HttpStatusCode.NoContent, reopened.StatusCode);
        Assert.Null(Row(first).ClosedAt);
        var cardsAfterReopen = await OverviewAsync(api, workspace);
        Assert.Equal(2, cardsAfterReopen.GetProperty("leads").GetInt32());

        // The enquiry is in exactly one broker's list: the one who owns it. A broker reads their own book, so the
        // other broker's board does not hold it and the admin's board holds both.
        var ownerToken = await SignInAsync(api, workspace, "Broker Two");
        var otherToken = await SignInAsync(api, workspace, "Broker One");
        var ownerList = await (await api.GetAsync("/api/admin/leads", ownerToken, workspace.Slug)).BodyAsync();
        var otherList = await (await api.GetAsync("/api/admin/leads", otherToken, workspace.Slug)).BodyAsync();
        Assert.Contains(ownerList.GetProperty("items").EnumerateArray(), row => row.GetProperty("id").GetGuid() == first);
        Assert.DoesNotContain(otherList.GetProperty("items").EnumerateArray(), row => row.GetProperty("id").GetGuid() == first);
        Assert.DoesNotContain(otherList.GetProperty("items").EnumerateArray(), row => row.GetProperty("id").GetGuid() == second);

        // The composer's audience moves with the board, because it counts the same rows: two enquiries, neither spam.
        var audience = await (await api.GetAsync("/api/admin/audiences", workspace.AdminToken, workspace.Slug)).BodyAsync();
        Assert.Equal(2, audience.GetProperty("leads").GetInt32());

        // Spam is the one status the audience leaves out, and the closed share follows it.
        var spam = await api.PatchAsync($"/api/admin/leads/{second}/status", new { status = "spam" },
            workspace.AdminToken, workspace.Slug);
        Assert.Equal(HttpStatusCode.NoContent, spam.StatusCode);
        var afterSpam = await (await api.GetAsync("/api/admin/audiences", workspace.AdminToken, workspace.Slug)).BodyAsync();
        Assert.Equal(1, afterSpam.GetProperty("leads").GetInt32());
    }

    private async Task<string> SignInAsync(Api api, Workspace workspace, string fullName)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var email = await db.Users.IgnoreQueryFilters()
            .Where(u => u.TenantId == workspace.Id && u.FullName == fullName)
            .Select(u => u.Email!).SingleAsync();
        var login = await api.PostAsync("/api/auth/login",
            new { email, password = ApiFactory.MemberPassword }, null, workspace.Slug);
        Assert.True(login.IsSuccessStatusCode, await login.TextAsync());
        return (await login.BodyAsync()).GetProperty("token").GetString()!;
    }
}
