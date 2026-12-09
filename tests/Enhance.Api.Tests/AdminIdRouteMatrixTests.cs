using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Every admin route that takes an id, called by every back-office role with a real id that belongs to a colleague
/// in the same workspace. The table below is the answer, route by route: which roles are meant to reach the row,
/// and for the rest a refusal that does not confirm the row exists.
///
/// Two rules are asserted for every cell: never a 500 (a crash tells the caller the row exists), and for a role
/// that is meant to be refused, 403 or 404 with none of the row in the body.
///
/// Where a whole role set is allowed, that is a decision and not an oversight: the site content, the media library
/// and the workspace settings belong to the workspace, so every member of staff works on the same one. Everything
/// that belongs to a person (an enquiry, an appointment, an unfinished upload) is theirs alone, and a manager.
/// Campaigns, projects, properties, people and the permission rows are Admin only, so a lower role never reaches
/// the handler at all.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class AdminIdRouteMatrixTests
{
    private readonly ApiFactory _factory;

    public AdminIdRouteMatrixTests(ApiFactory factory) => _factory = factory;

    private sealed record Rows(Guid UserId, string UserToken, Guid LeadId, Guid PropertyId, Guid ProjectId,
        Guid CampaignId, Guid ViewingId, Guid UploadId, Guid NavId, Guid SectionId, Guid SectionItemId);

    private async Task<Rows> BuildAsync()
    {
        using var api = new Api(_factory);
        var email = $"matrix-{Guid.NewGuid():N}@alpha.local";
        var created = await api.PostAsync("/api/admin/users",
            new { email, fullName = "Matrix Sales", password = ApiFactory.MemberPassword, role = "Sales" }, _factory.OperatorToken);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var userId = (await created.BodyAsync()).GetProperty("id").GetGuid();
        var userToken = (await (await api.PostAsync("/api/auth/login", new { email, password = ApiFactory.MemberPassword })).BodyAsync())
            .GetProperty("token").GetString()!;

        var submitted = await api.PostAsync("/api/leads",
            new { name = "Matrix Visitor", email = $"mv-{Guid.NewGuid():N}@example.com", message = "hello" }, slug: ApiFactory.AlphaSlug);
        var leadId = (await submitted.BodyAsync()).GetProperty("id").GetGuid();
        Assert.True((await api.PutAsync($"/api/admin/leads/{leadId}/owner", new { ownerId = userId }, _factory.OperatorToken)).IsSuccessStatusCode);

        var property = await api.PostAsync("/api/admin/properties", new
        {
            title = "Matrix Listing", description = "theirs", price = 800_000m, bedrooms = 2, bathrooms = 1, areaSqm = 100.0,
            city = "Cairo", district = "New Cairo", isPublished = true, isFeatured = false, agentId = userId
        }, _factory.OperatorToken);
        var propertyId = (await property.BodyAsync()).GetProperty("id").GetGuid();

        var project = await api.PostAsync("/api/admin/projects", new
        {
            name = "Matrix Project", description = "theirs", city = "Cairo", district = "New Cairo", isPublished = true
        }, _factory.OperatorToken);
        var projectId = (await project.BodyAsync()).GetProperty("id").GetGuid();

        var campaign = await api.PostAsync("/api/admin/campaigns",
            new { name = "Matrix Campaign", subject = "Hi", htmlBody = "<p>hi</p>", audience = "everyone" }, _factory.OperatorToken);
        var campaignId = campaign.IsSuccessStatusCode ? (await campaign.BodyAsync()).GetProperty("id").GetGuid() : Guid.Empty;

        var upload = await api.PostAsync("/api/admin/uploads",
            new { fileName = "matrix.jpg", contentType = "image/jpeg", sizeBytes = 2048 }, userToken);
        var uploadId = (await upload.BodyAsync()).GetProperty("id").GetGuid();

        var availability = await (await api.GetAsync($"/api/viewings/availability?propertyId={propertyId}&days=14", slug: ApiFactory.AlphaSlug)).BodyAsync();
        var slot = availability.GetProperty("slots")[0].GetProperty("startsAt").GetString();
        var booking = await api.PostAsync("/api/viewings", new
        {
            propertyId, startsAt = slot, name = "Matrix Visitor", email = $"mb-{Guid.NewGuid():N}@example.com", phone = "+201124861015"
        }, slug: ApiFactory.AlphaSlug);
        Assert.True(booking.IsSuccessStatusCode, await booking.TextAsync());
        var viewingId = (await booking.BodyAsync()).GetProperty("id").GetGuid();
        Assert.True((await api.PutAsync($"/api/admin/viewings/{viewingId}/owner", new { ownerId = userId }, _factory.OperatorToken)).IsSuccessStatusCode);

        var nav = await (await api.GetAsync("/api/admin/content/nav", _factory.OperatorToken)).BodyAsync();
        var navId = nav.ValueKind == System.Text.Json.JsonValueKind.Array && nav.GetArrayLength() > 0
            ? nav[0].GetProperty("id").GetGuid() : Guid.Empty;
        var page = await (await api.GetAsync("/api/admin/content/pages/home", _factory.OperatorToken)).BodyAsync();
        var sectionId = page.TryGetProperty("sections", out var sections) && sections.GetArrayLength() > 0
            ? sections[0].GetProperty("id").GetGuid() : Guid.Empty;

        // One section item of the colleague's own, so the two item routes are called with an id that exists and
        // belongs to them rather than to the caller.
        var item = sectionId == Guid.Empty
            ? null
            : await api.PostAsync($"/api/admin/content/sections/{sectionId}/items",
                new { title = "Matrix Item", body = "theirs" }, _factory.OperatorToken);
        var sectionItemId = item is not null && item.IsSuccessStatusCode
            ? (await item.BodyAsync()).GetProperty("id").GetGuid()
            : Guid.Empty;

        return new Rows(userId, userToken, leadId, propertyId, projectId, campaignId, viewingId, uploadId, navId,
            sectionId, sectionItemId);
    }

    public static TheoryData<string, string, string> Cases()
    {
        // label, method, who may reach it: "admin" | "managers" | "owner" | "staff"
        var data = new TheoryData<string, string, string>();
        foreach (var (label, method, who) in new[]
        {
            ("campaign get", "GET", "admin"),
            ("campaign send", "POST", "admin"),
            ("campaign delete", "DELETE", "admin"),
            ("project put", "PUT", "admin"),
            ("project delete", "DELETE", "admin"),
            ("property get", "GET", "admin"),
            ("property put", "PUT", "admin"),
            ("property delete", "DELETE", "admin"),
            ("person active", "PATCH", "admin"),
            ("person avatar", "POST", "admin"),
            ("permission row", "GET", "admin"),
            ("permission switch", "PUT", "admin"),
            ("permission reset", "DELETE", "admin"),
            ("enquiry status", "PATCH", "owner"),
            ("enquiry next step", "PUT", "owner"),
            ("enquiry owner", "PUT", "managers"),
            ("appointment status", "PATCH", "owner"),
            ("appointment owner", "PUT", "managers"),
            ("upload session", "GET", "owner"),
            ("upload part", "PUT", "owner"),
            ("upload complete", "POST", "owner"),
            ("upload abort", "DELETE", "owner"),
            ("site nav", "PUT", "staff"),
            ("site section", "PUT", "staff"),
            ("site section item", "POST", "staff"),
            ("site section item put", "PUT", "staff"),
            ("site section item delete", "DELETE", "staff"),
            ("site page", "GET", "staff"),
            // Admin-only rows: a lower role never reaches the handler. The role-level switches target Customer, a
            // role no test signs in as, so the allowed Admin cell changes nothing another test depends on.
            ("permission role row", "GET", "admin"),
            ("permission role switch", "PUT", "admin"),
            ("permission role reset", "DELETE", "admin"),
            ("permission module switch", "PUT", "admin"),
            ("deleted restore", "POST", "admin"),
        }) data.Add(label, method, who);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Every_role_against_an_id_that_belongs_to_a_colleague(string label, string method, string who)
    {
        var rows = await BuildAsync();
        using var api = new Api(_factory);

        var path = label switch
        {
            "campaign get" or "campaign delete" => $"/api/admin/campaigns/{rows.CampaignId}",
            "campaign send" => $"/api/admin/campaigns/{rows.CampaignId}/send",
            "project put" or "project delete" => $"/api/admin/projects/{rows.ProjectId}",
            "property get" or "property put" or "property delete" => $"/api/admin/properties/{rows.PropertyId}",
            "person active" => $"/api/admin/users/{rows.UserId}/active",
            "person avatar" => $"/api/admin/users/{rows.UserId}/avatar",
            "permission row" => $"/api/admin/permissions/user/{rows.UserId}",
            "permission switch" => $"/api/admin/permissions/user/{rows.UserId}/admin.reports",
            "permission reset" => $"/api/admin/permissions/user/{rows.UserId}/overrides",
            "enquiry status" => $"/api/admin/leads/{rows.LeadId}/status",
            "enquiry next step" => $"/api/admin/leads/{rows.LeadId}/next-step",
            "enquiry owner" => $"/api/admin/leads/{rows.LeadId}/owner",
            "appointment status" => $"/api/admin/viewings/{rows.ViewingId}/status",
            "appointment owner" => $"/api/admin/viewings/{rows.ViewingId}/owner",
            "upload session" or "upload abort" => $"/api/admin/uploads/{rows.UploadId}",
            "upload part" => $"/api/admin/uploads/{rows.UploadId}/parts/0",
            "upload complete" => $"/api/admin/uploads/{rows.UploadId}/complete",
            "site nav" => $"/api/admin/content/nav/{rows.NavId}",
            "site section" => $"/api/admin/content/sections/{rows.SectionId}",
            "site section item" => $"/api/admin/content/sections/{rows.SectionId}/items",
            "site section item put" or "site section item delete" =>
                $"/api/admin/content/sections/{rows.SectionId}/items/{rows.SectionItemId}",
            "permission role row" => "/api/admin/permissions/role/Customer",
            "permission role switch" or "permission role reset" => "/api/admin/permissions/role/Customer/admin.reports",
            "permission module switch" => $"/api/admin/permissions/user/{rows.UserId}/module/admin",
            "deleted restore" => $"/api/admin/deleted/project/{rows.ProjectId}/restore",
            "site page" => "/api/admin/content/pages/home",
            _ => throw new ArgumentOutOfRangeException(nameof(label))
        };

        // A body that would change something if the role were allowed through, so a refusal is a real refusal.
        object? body = label switch
        {
            "campaign send" or "upload complete" or "person avatar" or "site section item" => new { },
            "project put" => new { name = "Hijacked", city = "Cairo", district = "Giza", isPublished = true },
            "property put" => new { title = "Hijacked", price = 1m, bedrooms = 1, bathrooms = 1, areaSqm = 10.0, city = "Cairo", district = "Giza", isPublished = true },
            "person active" => new { isActive = false },
            "permission switch" => new { isVisible = false },
            "enquiry status" => new { status = "closed" },
            "enquiry next step" => new { nextStep = "hijacked" },
            "enquiry owner" => new { ownerId = Guid.Empty },
            "appointment status" => new { status = "cancelled" },
            "appointment owner" => new { ownerId = Guid.Empty },
            "site nav" => new { label = "hijacked", url = "/hijacked", sortOrder = 99 },
            "site section" => new { title = "hijacked" },
            "site section item put" => new { title = "hijacked" },
            "permission role switch" or "permission module switch" => new { isVisible = false },
            "deleted restore" => new { },
            _ => null
        };

        var roles = new (string Kind, string Name, string Token)[]
        {
            ("admin", "Admin", _factory.OperatorToken),
            ("managers", "Manager", _factory.ManagerToken),
            ("staff", "Sales", _factory.SalesToken),
            ("staff", "Editor", _factory.EditorToken),
            ("owner", "the person it belongs to", rows.UserToken),
        };

        foreach (var (kind, name, token) in roles)
        {
            var allowed = who switch
            {
                "admin" => kind == "admin",
                "managers" => kind is "admin" or "managers",
                "owner" => kind is "admin" or "managers" or "owner",
                _ => true
            };

            var response = await api.SendAsync(new HttpMethod(method), path, body, token, ApiFactory.AlphaSlug);
            var text = await response.TextAsync();

            Assert.True((int)response.StatusCode < 500, $"{label} as {name} answered {(int)response.StatusCode}: {text}");
            if (allowed) continue;

            Assert.True(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound,
                $"{label} as {name} answered {(int)response.StatusCode}; a lower role must be refused, not told the row exists");
            Assert.DoesNotContain("Matrix Visitor", text);
            Assert.DoesNotContain("Matrix Listing", text);
        }
    }
}
