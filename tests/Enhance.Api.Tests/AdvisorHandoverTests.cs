using System.Net;
using System.Text.Json;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// An enquiry must never end up on an account nobody can sign in as. Switching a person off is therefore refused
/// while they hold open enquiries, the refusal says how many, and one action moves them by the same routing rule a
/// new enquiry follows. These tests hold all three parts, and the first one fails on the behaviour that came before:
/// a deactivation that quietly left the pipeline stranded.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class AdvisorHandoverTests
{
    private readonly ApiFactory _factory;

    public AdvisorHandoverTests(ApiFactory factory) => _factory = factory;

    private async Task<Guid> AdvisorAsync(Api api, string email)
    {
        var created = await api.PostAsync("/api/admin/users",
            new { email, fullName = "Advisor One", password = ApiFactory.MemberPassword, role = "Sales" }, _factory.OperatorToken);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        return (await created.BodyAsync()).GetProperty("id").GetGuid();
    }

    /// <summary>A real enquiry, made the way a visitor makes one, then handed to the advisor by a manager.</summary>
    private async Task<Guid> LeadForAsync(Api api, Guid ownerId, string name)
    {
        var created = await api.PostAsync("/api/leads", new
        {
            name,
            email = $"{name.ToLowerInvariant().Replace(' ', '-')}-{Guid.NewGuid():N}@lead.local",
            phone = "+201000000000",
            message = "Looking for a two bedroom flat in New Cairo"
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.BodyAsync()).GetProperty("id").GetGuid();

        // The hand-over answers with the row it now holds, so a screen shows the move instead of assuming it.
        var assigned = await api.PutAsync($"/api/admin/leads/{id}/owner", new { ownerId }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);
        return id;
    }

    private async Task<JsonElement> LeadAsync(Api api, Guid id)
    {
        var page = await api.GetAsync("/api/admin/leads?pageSize=100", _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var body = await page.BodyAsync();
        return body.GetProperty("items").EnumerateArray().First(i => i.GetProperty("id").GetGuid() == id);
    }

    private async Task<JsonElement> UserAsync(Api api, Guid id)
    {
        var page = await api.GetAsync("/api/admin/users?pageSize=100", _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var body = await page.BodyAsync();
        return body.GetProperty("items").EnumerateArray().First(i => i.GetProperty("id").GetGuid() == id);
    }

    private async Task<JsonElement> RoutingRowAsync(Api api, Guid userId)
    {
        var response = await api.GetAsync("/api/admin/leads/routing", _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.BodyAsync();
        return body.GetProperty("team").EnumerateArray().First(r => r.GetProperty("ownerId").GetGuid() == userId);
    }

    [Fact]
    public async Task Switching_off_an_advisor_who_holds_open_enquiries_is_refused_and_says_how_many()
    {
        using var api = new Api(_factory);
        var advisor = await AdvisorAsync(api, $"hold-{Guid.NewGuid():N}@alpha.local");
        var first = await LeadForAsync(api, advisor, "First Buyer");
        var second = await LeadForAsync(api, advisor, "Second Buyer");

        var refused = await api.PatchAsync($"/api/admin/users/{advisor}/active", new { isActive = false }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var problem = await refused.BodyAsync();
        Assert.Equal(2, problem.GetProperty("openLeads").GetInt32());
        Assert.Equal(advisor, problem.GetProperty("userId").GetGuid());
        Assert.Equal($"/api/admin/users/{advisor}/handover", problem.GetProperty("handoverUrl").GetString());

        // Refused means nothing happened: the account is still usable and both enquiries are still theirs, because
        // moving somebody's pipeline is a decision, not a side effect of switching them off.
        Assert.True((await UserAsync(api, advisor)).GetProperty("isActive").GetBoolean());
        Assert.Equal(advisor, (await LeadAsync(api, first)).GetProperty("ownerId").GetGuid());
        Assert.Equal(advisor, (await LeadAsync(api, second)).GetProperty("ownerId").GetGuid());
    }

    [Fact]
    public async Task Handover_moves_every_open_enquiry_and_then_the_account_can_be_switched_off()
    {
        using var api = new Api(_factory);
        var advisor = await AdvisorAsync(api, $"handover-{Guid.NewGuid():N}@alpha.local");
        var open = new[]
        {
            await LeadForAsync(api, advisor, "Open One"),
            await LeadForAsync(api, advisor, "Open Two"),
            await LeadForAsync(api, advisor, "Open Three")
        };
        // A closed enquiry is finished work, not a reason to hold the account open.
        var closed = await LeadForAsync(api, advisor, "Closed One");
        Assert.Equal(HttpStatusCode.NoContent,
            (await api.PatchAsync($"/api/admin/leads/{closed}/status", new { status = "Closed" }, _factory.OperatorToken)).StatusCode);

        var handover = await api.PostAsync($"/api/admin/users/{advisor}/handover", null, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, handover.StatusCode);
        var result = await handover.BodyAsync();
        Assert.Equal(3, result.GetProperty("moved").GetInt32());
        Assert.Equal(0, result.GetProperty("unassigned").GetInt32());
        Assert.Equal(3, result.GetProperty("leads").GetArrayLength());

        // Every open enquiry left the account, each with a reason recorded the way the router records one, and none
        // of them came back to the person being emptied.
        foreach (var id in open)
        {
            var lead = await LeadAsync(api, id);
            Assert.NotEqual(advisor, lead.GetProperty("ownerId").GetGuid());
            Assert.False(string.IsNullOrWhiteSpace(lead.GetProperty("routingReason").GetString()));
        }
        Assert.Equal(0, (await RoutingRowAsync(api, advisor)).GetProperty("openLeads").GetInt32());
        // The finished one is untouched: a handover moves open work and leaves history where it is.
        Assert.Equal(advisor, (await LeadAsync(api, closed)).GetProperty("ownerId").GetGuid());

        Assert.Equal(HttpStatusCode.NoContent,
            (await api.PatchAsync($"/api/admin/users/{advisor}/active", new { isActive = false }, _factory.OperatorToken)).StatusCode);
        Assert.False((await UserAsync(api, advisor)).GetProperty("isActive").GetBoolean());
    }

    [Fact]
    public async Task An_advisor_with_nothing_open_is_switched_off_as_before()
    {
        using var api = new Api(_factory);
        var advisor = await AdvisorAsync(api, $"idle-{Guid.NewGuid():N}@alpha.local");

        Assert.Equal(HttpStatusCode.NoContent,
            (await api.PatchAsync($"/api/admin/users/{advisor}/active", new { isActive = false }, _factory.OperatorToken)).StatusCode);
        Assert.False((await UserAsync(api, advisor)).GetProperty("isActive").GetBoolean());
    }

    [Fact]
    public async Task Handing_over_is_behind_the_same_door_as_switching_someone_off()
    {
        using var api = new Api(_factory);
        var advisor = await AdvisorAsync(api, $"door-{Guid.NewGuid():N}@alpha.local");
        await LeadForAsync(api, advisor, "Door Buyer");

        // A manager cannot do either: the users screen is the admin's, and moving a person's book is the same act.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.PatchAsync($"/api/admin/users/{advisor}/active", new { isActive = false }, _factory.ManagerToken, ApiFactory.AlphaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.PostAsync($"/api/admin/users/{advisor}/handover", null, _factory.ManagerToken, ApiFactory.AlphaSlug)).StatusCode);
    }

    [Fact]
    public async Task An_enquiry_keeps_the_name_of_the_person_it_came_from()
    {
        using var api = new Api(_factory);
        // One advisor for both halves of this: a person is a seat on the workspace's plan and the suite runs close to
        // its limit, so a test that adds two people is a test that fails somebody else's.
        var advisor = await AdvisorAsync(api, $"previous-{Guid.NewGuid():N}@alpha.local");
        var advisorName = (await UserAsync(api, advisor)).GetProperty("fullName").GetString();
        Assert.False(string.IsNullOrWhiteSpace(advisorName));

        // By hand: the admin hands one enquiry to the advisor and then takes it back.
        var byHand = await LeadForAsync(api, advisor, "By Hand Buyer");
        var me = (await (await api.GetAsync("/api/auth/me", _factory.OperatorToken)).BodyAsync())
            .GetProperty("id").GetGuid();
        var moved = await api.PutAsync($"/api/admin/leads/{byHand}/owner",
            new { ownerId = me, sawOwnerId = advisor.ToString() }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        Assert.Equal(advisorName, (await moved.BodyAsync()).GetProperty("previousOwnerName").GetString());
        Assert.Equal(advisorName, (await LeadAsync(api, byHand)).GetProperty("previousOwnerName").GetString());

        // And by the switch-off's own handover, which is the case the console promises an admin about.
        var handedOver = await LeadForAsync(api, advisor, "Handed Over Buyer");
        var handover = await api.PostAsync($"/api/admin/users/{advisor}/handover", null, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, handover.StatusCode);

        // The row answers who holds it now and who held it before. Switching a person off promises that their name
        // stays on every enquiry they touched; a handover is the moment that promise is kept or broken, and it used to
        // be broken: the row changed owner and nothing on it said who it came from.
        var row = await LeadAsync(api, handedOver);
        Assert.Equal(advisorName, row.GetProperty("previousOwnerName").GetString());
        Assert.False(string.IsNullOrWhiteSpace(row.GetProperty("lastMovedByName").GetString()));
        Assert.NotEqual(advisor, row.GetProperty("ownerId").GetGuid());

        // And the record behind the row, so the fact does not depend on the enquiry still being on a page.
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var move = await db.LeadAssignments.IgnoreQueryFilters()
                .Where(m => m.LeadId == handedOver).OrderByDescending(m => m.At).FirstAsync();
            Assert.Equal(advisor, move.FromOwnerId);
            Assert.Equal(advisorName, move.FromOwnerName);
            Assert.NotNull(move.ByUserId);
            Assert.False(string.IsNullOrWhiteSpace(move.ByUserName));
            Assert.False(string.IsNullOrWhiteSpace(move.Reason));
        }

        // Switching the account off afterwards takes nothing away from the record.
        Assert.Equal(HttpStatusCode.NoContent,
            (await api.PatchAsync($"/api/admin/users/{advisor}/active", new { isActive = false }, _factory.OperatorToken)).StatusCode);
        Assert.Equal(advisorName, (await LeadAsync(api, handedOver)).GetProperty("previousOwnerName").GetString());
    }

    [Fact]
    public async Task A_closed_enquiry_stops_holding_the_account_open()
    {
        using var api = new Api(_factory);
        var advisor = await AdvisorAsync(api, $"closed-{Guid.NewGuid():N}@alpha.local");
        var finished = await LeadForAsync(api, advisor, "Finished Buyer");
        var stillOpen = await LeadForAsync(api, advisor, "Still Open Buyer");

        // Closing is the console's status control: the same route, the same body.
        Assert.Equal(HttpStatusCode.NoContent,
            (await api.PatchAsync($"/api/admin/leads/{finished}/status", new { status = "Closed" }, _factory.OperatorToken)).StatusCode);

        // One open enquiry left, so the refusal names one and not two: finished work is not a reason to hold an account
        // open, which is the whole point of putting a status control on the row.
        var refused = await api.PatchAsync($"/api/admin/users/{advisor}/active", new { isActive = false }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(1, (await refused.BodyAsync()).GetProperty("openLeads").GetInt32());

        // The handover takes the open one and leaves the finished one where it is.
        var handover = await api.PostAsync($"/api/admin/users/{advisor}/handover", null, _factory.OperatorToken);
        Assert.Equal(1, (await handover.BodyAsync()).GetProperty("moved").GetInt32());
        Assert.Equal(advisor, (await LeadAsync(api, finished)).GetProperty("ownerId").GetGuid());
        Assert.NotEqual(advisor, (await LeadAsync(api, stillOpen)).GetProperty("ownerId").GetGuid());

        // And now the account can be switched off, with the finished work still theirs.
        Assert.Equal(HttpStatusCode.NoContent,
            (await api.PatchAsync($"/api/admin/users/{advisor}/active", new { isActive = false }, _factory.OperatorToken)).StatusCode);
        var after = await LeadAsync(api, finished);
        Assert.Equal(advisor, after.GetProperty("ownerId").GetGuid());
        Assert.Equal("closed", after.GetProperty("status").GetString());

        // Reopening takes the closed date back, so a row cannot read open while still carrying the day it closed.
        Assert.Equal(HttpStatusCode.NoContent,
            (await api.PatchAsync($"/api/admin/leads/{finished}/status", new { status = "Contacted" }, _factory.OperatorToken)).StatusCode);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.Leads.IgnoreQueryFilters().FirstAsync(l => l.Id == finished);
        Assert.Null(row.ClosedAt);
        Assert.Equal(LeadStatus.Contacted, row.Status);
    }
}
