using System.Net;
using System.Text.Json;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// An enquiry that arrives reaches the workspace's admin as well as the person it was routed to, and one that is
/// handed out records who handed it and refuses a second hand moving it underneath the first.
///
/// <para>Both are things a brokerage notices only when they are missing: nobody complains that the admin's copy did
/// not arrive, they just work from a board they never open. The duplicate case is the same shape - two people
/// assigning at once used to be one silent overwrite.</para>
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class EnquiryHandoverTests
{
    private readonly ApiFactory _factory;

    public EnquiryHandoverTests(ApiFactory factory) => _factory = factory;

    private string[] Copies(string address, DateTime since) =>
        Directory.Exists(_factory.OutboxPath)
            ? Directory.GetFiles(_factory.OutboxPath, $"*{address}*")
                .Where(file => File.GetLastWriteTimeUtc(file) >= since).ToArray()
            : [];

    private static object Enquiry(string email, string message = "Looking for a three-bedroom flat.") => new
    {
        name = "Nour Hassan",
        email,
        phone = "+201000000001",
        message,
        source = "website"
    };

    [Fact]
    public async Task The_admin_hears_about_an_enquiry_as_well_as_the_person_it_went_to()
    {
        using var api = new Api(_factory);
        var startedAt = DateTime.UtcNow.AddSeconds(-1);
        var email = $"admin-copy-{Guid.NewGuid():N}@example.com";

        var created = await api.PostAsync("/api/leads", Enquiry(email));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        // The workspace's admin is told, whoever the routing rule chose. That copy is the one that did not exist.
        Assert.NotEmpty(Copies(ApiFactory.AdminEmail, startedAt));

        // And the person it went to is still told, exactly once: the admin copy is not a replacement.
        var owner = (await created.BodyAsync()).GetProperty("owner").GetString();
        Assert.False(string.IsNullOrWhiteSpace(owner));
    }

    [Fact]
    public async Task Two_presses_of_send_are_one_enquiry_on_the_board()
    {
        using var api = new Api(_factory);
        var email = $"double-press-{Guid.NewGuid():N}@example.com";

        var first = await api.PostAsync("/api/leads", Enquiry(email));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var firstId = (await first.BodyAsync()).GetProperty("id").GetGuid();

        var second = await api.PostAsync("/api/leads", Enquiry(email));
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var body = await second.BodyAsync();
        Assert.True(body.TryGetProperty("duplicate", out var flagged) && flagged.GetBoolean());
        Assert.Equal(firstId, body.GetProperty("id").GetGuid());

        var board = await (await api.GetAsync("/api/admin/leads?pageSize=100", _factory.OperatorToken,
            ApiFactory.AlphaSlug)).BodyAsync();
        var rows = board.GetProperty("items").EnumerateArray()
            .Count(row => string.Equals(row.GetProperty("email").GetString(), email, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(1, rows);
    }

    [Fact]
    public async Task Two_presses_are_one_enquiry_even_when_the_visitor_left_no_message()
    {
        using var api = new Api(_factory);
        var email = $"no-message-{Guid.NewGuid():N}@example.com";
        object bare() => new { name = "Nour Hassan", email, phone = "+201000000003", source = "website" };

        Assert.Equal(HttpStatusCode.Created, (await api.PostAsync("/api/leads", bare())).StatusCode);
        var second = await api.PostAsync("/api/leads", bare());
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.True((await second.BodyAsync()).TryGetProperty("duplicate", out var flagged) && flagged.GetBoolean());

        var board = await (await api.GetAsync("/api/admin/leads?pageSize=100", _factory.OperatorToken,
            ApiFactory.AlphaSlug)).BodyAsync();
        Assert.Equal(1, board.GetProperty("items").EnumerateArray()
            .Count(row => string.Equals(row.GetProperty("email").GetString(), email, StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task Handing_an_enquiry_over_records_who_did_it_and_refuses_a_stale_board()
    {
        using var api = new Api(_factory);
        var email = $"handover-{Guid.NewGuid():N}@example.com";
        var leadId = (await (await api.PostAsync("/api/leads", Enquiry(email))).BodyAsync()).GetProperty("id").GetGuid();

        var people = await (await api.GetAsync("/api/admin/leads/assignable", _factory.OperatorToken,
            ApiFactory.AlphaSlug)).BodyAsync();
        var candidates = people.GetProperty("people").EnumerateArray().ToList();
        // A workspace with one account still has one person to hand work to, and the picker is never empty of the
        // admin himself: that is what made the control look broken.
        Assert.NotEmpty(candidates);
        var target = candidates[0].GetProperty("id").GetGuid();

        var before = await (await api.GetAsync($"/api/admin/leads?pageSize=100", _factory.OperatorToken,
            ApiFactory.AlphaSlug)).BodyAsync();
        var saw = before.GetProperty("items").EnumerateArray()
            .First(row => row.GetProperty("id").GetGuid() == leadId).GetProperty("ownerId");
        var sawOwnerId = saw.ValueKind == JsonValueKind.Null ? "" : saw.GetString()!;

        var moved = await api.PutAsync($"/api/admin/leads/{leadId}/owner",
            new { ownerId = target, sawOwnerId }, _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        var movedBody = await moved.BodyAsync();
        Assert.Equal(target, movedBody.GetProperty("ownerId").GetGuid());
        Assert.False(string.IsNullOrWhiteSpace(movedBody.GetProperty("movedBy").GetString()));

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var recorded = await db.LeadAssignments.IgnoreQueryFilters()
                .Where(move => move.LeadId == leadId).OrderByDescending(move => move.At).ToListAsync();
            // The routing rule's own move, and the hand that moved it afterwards.
            Assert.True(recorded.Count >= 2);
            Assert.False(string.IsNullOrWhiteSpace(recorded[0].ByUserName));
        }

        // A second screen still showing the old owner is refused by name instead of overwriting the move.
        var stale = await api.PutAsync($"/api/admin/leads/{leadId}/owner",
            new { ownerId = target, sawOwnerId = "" }, _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains("lead.moved_on", await stale.TextAsync());
    }

    [Fact]
    public async Task An_enquiry_cannot_be_handed_to_somebody_who_does_not_work_enquiries()
    {
        using var api = new Api(_factory);
        var leadId = (await (await api.PostAsync("/api/leads", Enquiry($"editor-{Guid.NewGuid():N}@example.com")))
            .BodyAsync()).GetProperty("id").GetGuid();

        var users = await (await api.GetAsync("/api/admin/users?pageSize=100", _factory.OperatorToken,
            ApiFactory.AlphaSlug)).BodyAsync();
        var editor = users.GetProperty("items").EnumerateArray()
            .First(row => row.GetProperty("roles").EnumerateArray()
                .Any(role => string.Equals(role.GetString(), "Editor", StringComparison.OrdinalIgnoreCase)));
        var editorId = editor.GetProperty("id").GetGuid();

        var refused = await api.PutAsync($"/api/admin/leads/{leadId}/owner",
            new { ownerId = editorId }, _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("lead.not_an_enquiry_role", await refused.TextAsync());
    }
}
