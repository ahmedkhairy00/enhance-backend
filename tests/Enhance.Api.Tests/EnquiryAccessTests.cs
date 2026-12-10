using System.Net;
using System.Text.Json;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// An editor writes the site, not a customer's enquiry. The enquiry board and the routing board work is handed out
/// from are behind their own switch, so a content role is not offered the block at all; and even holding the switch,
/// a content role reads no enquiry that has nobody on it, because the unassigned pool belongs to whoever can assign.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class EnquiryAccessTests
{
    private const string Component = "admin.leads";

    private readonly ApiFactory _factory;

    public EnquiryAccessTests(ApiFactory factory) => _factory = factory;

    /// <summary>An enquiry nobody owns, written straight to the database so no routing rule decides it first.</summary>
    private async Task<Guid> UnownedLeadAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var lead = new Lead
        {
            TenantId = _factory.AlphaTenantId,
            Name = "Unowned visitor",
            Email = $"unowned-{Guid.NewGuid():N}@example.com",
            Source = "test",
            Status = LeadStatus.New,
            CreatedAt = DateTimeOffset.UtcNow
        };
        db.Leads.Add(lead);
        await db.SaveChangesAsync();
        return lead.Id;
    }

    private static List<Guid> Ids(JsonElement body) =>
        body.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToList();

    [Fact]
    public async Task An_editor_is_refused_the_enquiry_board_and_the_routing_board()
    {
        using var api = new Api(_factory);

        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.GetAsync("/api/admin/leads?pageSize=10", _factory.EditorToken, ApiFactory.AlphaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.GetAsync("/api/admin/leads/routing", _factory.EditorToken, ApiFactory.AlphaSlug)).StatusCode);

        // The switch is what the console's navigation reads, so the block is not offered to the editor either.
        var me = await (await api.GetAsync("/api/permissions/me", _factory.EditorToken, ApiFactory.AlphaSlug)).BodyAsync();
        var entry = me.GetProperty("components").EnumerateArray()
            .First(component => component.GetProperty("key").GetString() == Component);
        Assert.False(entry.GetProperty("visible").GetBoolean());

        // A salesperson holds it by default, which is what makes the same switch a real one rather than decoration.
        var sales = await (await api.GetAsync("/api/permissions/me", _factory.SalesToken, ApiFactory.AlphaSlug)).BodyAsync();
        var salesEntry = sales.GetProperty("components").EnumerateArray()
            .First(component => component.GetProperty("key").GetString() == Component);
        Assert.True(salesEntry.GetProperty("visible").GetBoolean());

        // A salesperson works enquiries, so the same route is open to them.
        Assert.Equal(HttpStatusCode.OK,
            (await api.GetAsync("/api/admin/leads?pageSize=10", _factory.SalesToken, ApiFactory.AlphaSlug)).StatusCode);
    }

    [Fact]
    public async Task An_editor_granted_the_block_still_reads_no_enquiry_that_has_nobody_on_it()
    {
        using var api = new Api(_factory);
        var unowned = await UnownedLeadAsync();

        var granted = await api.PutAsync($"/api/admin/permissions/role/Editor/{Component}", new { isVisible = true },
            _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.True(granted.IsSuccessStatusCode, await granted.TextAsync());
        try
        {
            var list = await api.GetAsync("/api/admin/leads?pageSize=100", _factory.EditorToken, ApiFactory.AlphaSlug);
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            Assert.DoesNotContain(unowned, Ids(await list.BodyAsync()));

            // The admin does see it: it is waiting for somebody who can hand it out.
            var adminList = await (await api.GetAsync("/api/admin/leads?pageSize=100", _factory.OperatorToken,
                ApiFactory.AlphaSlug)).BodyAsync();
            Assert.Contains(unowned, Ids(adminList));
        }
        finally
        {
            var back = await api.DeleteAsync($"/api/admin/permissions/role/Editor/{Component}",
                _factory.OperatorToken, ApiFactory.AlphaSlug);
            Assert.True(back.IsSuccessStatusCode, await back.TextAsync());
        }
    }
}
