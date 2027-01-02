using System.Net;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Broken access control inside one workspace: a person of a lower role takes a real id that belongs to a
/// colleague and calls the route. Tenant isolation does not catch this, because both rows are in the same
/// workspace; only an object level check does. Every answer here must be 403 or 404 with none of the row in the
/// body, and never a 500, which would tell the caller the row exists.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ObjectAuthorizationTests
{
    private readonly ApiFactory _factory;

    public ObjectAuthorizationTests(ApiFactory factory) => _factory = factory;

    private sealed record Colleague(Guid Id, string Token, Guid LeadId, Guid PropertyId, Guid ViewingId, Guid UploadId);

    /// <summary>A second salesperson in the same workspace, with one row of each kind that is theirs.</summary>
    private async Task<Colleague> ColleagueAsync()
    {
        using var api = new Api(_factory);
        var email = $"colleague-{Guid.NewGuid():N}@alpha.local";
        var created = await api.PostAsync("/api/admin/users",
            new { email, fullName = "Colleague Sales", password = ApiFactory.MemberPassword, role = "Sales" }, _factory.OperatorToken);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var id = (await created.BodyAsync()).GetProperty("id").GetGuid();
        var token = (await (await api.PostAsync("/api/auth/login", new { email, password = ApiFactory.MemberPassword })).BodyAsync())
            .GetProperty("token").GetString()!;

        var submitted = await api.PostAsync("/api/leads",
            new { name = "Colleague Visitor", email = $"cv-{Guid.NewGuid():N}@example.com", message = "hello" }, slug: ApiFactory.AlphaSlug);
        Assert.True(submitted.IsSuccessStatusCode, await submitted.TextAsync());
        var leadId = (await submitted.BodyAsync()).GetProperty("id").GetGuid();
        Assert.True((await api.PutAsync($"/api/admin/leads/{leadId}/owner", new { ownerId = id }, _factory.OperatorToken)).IsSuccessStatusCode);

        var property = await api.PostAsync("/api/admin/properties", new
        {
            title = "Colleague Listing", description = "theirs", price = 800_000m, bedrooms = 2, bathrooms = 1,
            areaSqm = 100.0, city = "Cairo", district = "New Cairo", isPublished = true, isFeatured = false, agentId = id
        }, _factory.OperatorToken);
        Assert.True(property.IsSuccessStatusCode, await property.TextAsync());
        var propertyId = (await property.BodyAsync()).GetProperty("id").GetGuid();

        Guid viewingId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var viewing = new Viewing
            {
                TenantId = _factory.AlphaTenantId, PropertyId = propertyId, LeadId = leadId, OwnerId = id,
                Name = "Colleague Visitor", Email = "cv@example.com", StartsAt = DateTimeOffset.UtcNow.AddDays(3),
                DurationMinutes = 60, Status = ViewingStatus.Requested
            };
            db.Viewings.Add(viewing);
            await db.SaveChangesAsync();
            viewingId = viewing.Id;
        }

        // The media library is the site's content, so an upload session is a manager's object; a salesperson is
        // refused at the door rather than at the row. Built by the manager, and still refused to the salesperson.
        var upload = await api.PostAsync("/api/admin/uploads",
            new { fileName = "theirs.jpg", contentType = "image/jpeg", sizeBytes = 2048 }, _factory.ManagerToken);
        Assert.True(upload.IsSuccessStatusCode, await upload.TextAsync());
        var uploadId = (await upload.BodyAsync()).GetProperty("id").GetGuid();

        return new Colleague(id, token, leadId, propertyId, viewingId, uploadId);
    }

    private static void AssertRefused(HttpResponseMessage response, string what) =>
        Assert.True(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound,
            $"{what} answered {(int)response.StatusCode}; a lower role must be refused, not told the row exists");

    [Fact]
    public async Task A_salesperson_cannot_open_or_move_a_colleagues_enquiry()
    {
        var colleague = await ColleagueAsync();
        using var api = new Api(_factory);

        AssertRefused(await api.PatchAsync($"/api/admin/leads/{colleague.LeadId}/status", new { status = "contacted" },
            _factory.SalesToken, ApiFactory.AlphaSlug), "PATCH lead status");
        AssertRefused(await api.PutAsync($"/api/admin/leads/{colleague.LeadId}/next-step", new { nextStep = "call them" },
            _factory.SalesToken, ApiFactory.AlphaSlug), "PUT lead next step");
        AssertRefused(await api.PutAsync($"/api/admin/leads/{colleague.LeadId}/owner", new { ownerId = Guid.NewGuid() },
            _factory.SalesToken, ApiFactory.AlphaSlug), "PUT lead owner");

        var board = await (await api.GetAsync("/api/admin/leads?pageSize=100", _factory.OperatorToken, ApiFactory.AlphaSlug)).BodyAsync();
        var row = board.GetProperty("items").EnumerateArray().First(l => l.GetProperty("id").GetGuid() == colleague.LeadId);
        Assert.Equal("new", row.GetProperty("status").GetString());
        Assert.Equal(colleague.Id, row.GetProperty("ownerId").GetGuid());
    }

    [Fact]
    public async Task A_salesperson_cannot_move_or_reassign_a_colleagues_appointment()
    {
        var colleague = await ColleagueAsync();
        using var api = new Api(_factory);

        AssertRefused(await api.PatchAsync($"/api/admin/viewings/{colleague.ViewingId}/status", new { status = "confirmed" },
            _factory.SalesToken, ApiFactory.AlphaSlug), "PATCH viewing status");
        AssertRefused(await api.PutAsync($"/api/admin/viewings/{colleague.ViewingId}/owner", new { ownerId = Guid.NewGuid() },
            _factory.SalesToken, ApiFactory.AlphaSlug), "PUT viewing owner");
    }

    [Fact]
    public async Task A_salesperson_cannot_read_write_finish_or_abort_a_colleagues_upload_session()
    {
        var colleague = await ColleagueAsync();
        using var api = new Api(_factory);

        var read = await api.GetAsync($"/api/admin/uploads/{colleague.UploadId}", _factory.SalesToken, ApiFactory.AlphaSlug);
        AssertRefused(read, "GET upload session");
        Assert.DoesNotContain("theirs.jpg", await read.TextAsync());

        AssertRefused(await api.PutAsync($"/api/admin/uploads/{colleague.UploadId}/parts/0",
            null, _factory.SalesToken, ApiFactory.AlphaSlug), "PUT upload part");
        AssertRefused(await api.PostAsync($"/api/admin/uploads/{colleague.UploadId}/complete",
            new { }, _factory.SalesToken, ApiFactory.AlphaSlug), "POST upload complete");
        AssertRefused(await api.DeleteAsync($"/api/admin/uploads/{colleague.UploadId}",
            _factory.SalesToken, ApiFactory.AlphaSlug), "DELETE upload session");

        // The manager who opened the session still reads it; only the door changed, not the row.
        var still = await api.GetAsync($"/api/admin/uploads/{colleague.UploadId}", _factory.ManagerToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, still.StatusCode);
        Assert.Equal("open", (await still.BodyAsync()).GetProperty("status").GetString(), ignoreCase: true);
    }

    /// <summary>
    /// The reads that are deliberately the whole workspace, written down so the next person sees the decision
    /// instead of inferring it: the catalogue is shared, the media library is attached to properties and projects
    /// rather than to a person, and the site content belongs to the workspace.
    /// </summary>
    [Fact]
    public async Task The_workspace_wide_reads_are_deliberate()
    {
        var colleague = await ColleagueAsync();
        using var api = new Api(_factory);

        // The unit catalogue is a workspace-wide read on purpose, and it now includes a salesperson: he cannot put a
        // unit into a contract he cannot see. The write routes beside it are still Admin and Manager - proved in
        // ListingsReadPermissionTests - so this is a read, not a door.
        Assert.Equal(HttpStatusCode.OK,
            (await api.GetAsync($"/api/admin/properties/{colleague.PropertyId}", _factory.SalesToken, ApiFactory.AlphaSlug)).StatusCode);
        // The media library and the site settings are the site's content: a salesperson is refused at the door,
        // and the manager who edits the site is let in. The catalogue reads below stay open to the workspace.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.GetAsync("/api/admin/media?pageSize=5", _factory.SalesToken, ApiFactory.AlphaSlug)).StatusCode);
        // The media library and the page text used to be a salesperson's to read, and a broker's sidebar showed them
        // because the API said yes. The policy moved to Manager, so the server refuses and the sidebar hides them with
        // no change on the front.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.GetAsync("/api/admin/media?pageSize=5", _factory.SalesToken, ApiFactory.AlphaSlug)).StatusCode);
        // Editing the workspace's own words is the manager's job: the site text, the hero and the navigation answer
        // 403 to a salesperson now that admin.content defaults to the console's two roles.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.GetAsync("/api/admin/content/settings", _factory.SalesToken, ApiFactory.AlphaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await api.GetAsync("/api/admin/media?pageSize=5", _factory.ManagerToken, ApiFactory.AlphaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await api.GetAsync("/api/admin/content/settings", _factory.ManagerToken, ApiFactory.AlphaSlug)).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.PutAsync($"/api/admin/properties/{colleague.PropertyId}", new
            {
                title = "Hijacked", price = 1m, bedrooms = 1, bathrooms = 1, areaSqm = 10.0, city = "Cairo", district = "Giza",
                isPublished = true, isFeatured = false
            }, _factory.SalesToken, ApiFactory.AlphaSlug)).StatusCode);
    }
}
