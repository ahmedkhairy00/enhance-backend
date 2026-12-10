using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// One workspace cannot reach another's rows, and X-Tenant cannot move a signed-in request. Every case below uses
/// a real id that exists in the other workspace, so a 404 means the boundary held and not that the row was missing.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class TenantIsolationTests
{
    private readonly ApiFactory _factory;

    public TenantIsolationTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Another_workspaces_property_cannot_be_read_written_or_deleted()
    {
        var ids = await _factory.ResourcesAsync();
        using var api = new Api(_factory);

        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync($"/api/admin/properties/{ids.AlphaPropertyId}", _factory.OperatorToken, ApiFactory.AlphaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync($"/api/admin/properties/{ids.AlphaPropertyId}", _factory.BetaAdminToken, ApiFactory.BetaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.PutAsync($"/api/admin/properties/{ids.AlphaPropertyId}", new
        {
            title = "Hijacked", price = 1m, bedrooms = 1, bathrooms = 1, areaSqm = 10.0, city = "Cairo", district = "Giza",
            isPublished = true, isFeatured = false
        }, _factory.BetaAdminToken, ApiFactory.BetaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.DeleteAsync($"/api/admin/properties/{ids.AlphaPropertyId}", _factory.BetaAdminToken, ApiFactory.BetaSlug)).StatusCode);

        // still there, still owned by alpha, still untouched
        var after = await api.GetAsync($"/api/admin/properties/{ids.AlphaPropertyId}", _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
        Assert.NotEqual("Hijacked", (await after.BodyAsync()).GetProperty("title").GetString());
    }

    [Fact]
    public async Task Another_workspaces_project_cannot_be_reached()
    {
        var ids = await _factory.ResourcesAsync();
        using var api = new Api(_factory);

        var alphaList = await (await api.GetAsync("/api/admin/projects?pageSize=100", _factory.OperatorToken, ApiFactory.AlphaSlug)).BodyAsync();
        var betaList = await (await api.GetAsync("/api/admin/projects?pageSize=100", _factory.BetaAdminToken, ApiFactory.BetaSlug)).BodyAsync();
        static IEnumerable<System.Text.Json.JsonElement> Rows(System.Text.Json.JsonElement body) =>
            body.ValueKind == System.Text.Json.JsonValueKind.Array
                ? body.EnumerateArray()
                : body.GetProperty("items").EnumerateArray();
        var alphaNames = Rows(alphaList).Select(p => p.GetProperty("name").GetString()).ToList();
        var betaNames = Rows(betaList).Select(p => p.GetProperty("name").GetString()).ToList();
        Assert.Contains("Beta Compound", betaNames);
        Assert.DoesNotContain("Beta Compound", alphaNames);
        Assert.NotEmpty(alphaNames);
        Assert.DoesNotContain(betaNames, n => alphaNames.Contains(n));

        Assert.Equal(HttpStatusCode.NotFound, (await api.PutAsync($"/api/admin/projects/{ids.AlphaProjectId}", new
        {
            name = "Hijacked", city = "Cairo", district = "Giza", isPublished = true, isFeatured = false
        }, _factory.BetaAdminToken, ApiFactory.BetaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.DeleteAsync($"/api/admin/projects/{ids.AlphaProjectId}", _factory.BetaAdminToken, ApiFactory.BetaSlug)).StatusCode);
    }

    [Fact]
    public async Task Another_workspaces_lead_cannot_be_changed()
    {
        var ids = await _factory.ResourcesAsync();
        using var api = new Api(_factory);

        Assert.Equal(HttpStatusCode.NoContent, (await api.PatchAsync($"/api/admin/leads/{ids.AlphaLeadId}/status", new { status = "contacted" }, _factory.OperatorToken, ApiFactory.AlphaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.PatchAsync($"/api/admin/leads/{ids.AlphaLeadId}/status", new { status = "spam" }, _factory.BetaAdminToken, ApiFactory.BetaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.PutAsync($"/api/admin/leads/{ids.AlphaLeadId}/owner", new { ownerId = ids.BetaUserId }, _factory.BetaAdminToken, ApiFactory.BetaSlug)).StatusCode);
    }

    [Fact]
    public async Task Another_workspaces_campaign_and_upload_are_invisible()
    {
        var ids = await _factory.ResourcesAsync();
        using var api = new Api(_factory);

        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync($"/api/admin/campaigns/{ids.BetaCampaignId}", _factory.BetaAdminToken, ApiFactory.BetaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync($"/api/admin/campaigns/{ids.BetaCampaignId}", _factory.OperatorToken, ApiFactory.AlphaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync($"/api/admin/uploads/{ids.BetaUploadId}", _factory.BetaAdminToken, ApiFactory.BetaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync($"/api/admin/uploads/{ids.BetaUploadId}", _factory.OperatorToken, ApiFactory.AlphaSlug)).StatusCode);
    }

    [Fact]
    public async Task Another_workspaces_person_cannot_be_switched_off()
    {
        var ids = await _factory.ResourcesAsync();
        using var api = new Api(_factory);

        Assert.Equal(HttpStatusCode.NotFound,
            (await api.PatchAsync($"/api/admin/users/{ids.AlphaUserId}/active", new { isActive = false }, _factory.BetaAdminToken, ApiFactory.BetaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await api.PostAsync($"/api/admin/users/{ids.AlphaUserId}/avatar", new { }, _factory.BetaAdminToken, ApiFactory.BetaSlug)).StatusCode);
    }

    [Fact]
    public async Task Lists_only_contain_the_callers_workspace()
    {
        using var api = new Api(_factory);
        var alpha = await (await api.GetAsync("/api/admin/properties?pageSize=100", _factory.OperatorToken, ApiFactory.AlphaSlug)).BodyAsync();
        var beta = await (await api.GetAsync("/api/admin/properties?pageSize=100", _factory.BetaAdminToken, ApiFactory.BetaSlug)).BodyAsync();

        var alphaTitles = alpha.GetProperty("items").EnumerateArray().Select(p => p.GetProperty("title").GetString()).ToList();
        var betaTitles = beta.GetProperty("items").EnumerateArray().Select(p => p.GetProperty("title").GetString()).ToList();
        Assert.Contains("Beta Villa", betaTitles);
        Assert.DoesNotContain("Beta Villa", alphaTitles);
        Assert.All(alphaTitles, t => Assert.False(betaTitles.Contains(t) && t == "Beta Villa"));
    }

    [Fact]
    public async Task Editing_the_site_in_one_workspace_does_not_change_the_other()
    {
        using var api = new Api(_factory);
        var before = (await (await api.GetAsync("/api/content/site", slug: ApiFactory.AlphaSlug)).BodyAsync())
            .GetProperty("settings").GetProperty("brand.name").GetString();

        var update = await api.PutAsync("/api/admin/content/settings", new
        {
            settings = new[] { new { key = "brand.name", value = "Beta Renamed", group = "brand" } }
        }, _factory.BetaAdminToken, ApiFactory.BetaSlug);
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);

        var alphaAfter = (await (await api.GetAsync("/api/content/site", slug: ApiFactory.AlphaSlug)).BodyAsync())
            .GetProperty("settings").GetProperty("brand.name").GetString();
        var betaAfter = (await (await api.GetAsync("/api/content/site", slug: ApiFactory.BetaSlug)).BodyAsync())
            .GetProperty("settings").GetProperty("brand.name").GetString();

        Assert.Equal(before, alphaAfter);
        Assert.Equal("Beta Renamed", betaAfter);
    }

    [Fact]
    public async Task The_header_can_confirm_but_never_move_a_token()
    {
        var ids = await _factory.ResourcesAsync();
        using var api = new Api(_factory);

        // confirms its own workspace, on any address
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/admin/properties", _factory.BetaAdminToken, ApiFactory.AlphaSlug, ApiFactory.BetaSlug)).StatusCode);
        // names another workspace: refused, and refused before any data is read
        var refused = await api.GetAsync($"/api/admin/properties/{ids.BetaPropertyId}", _factory.BetaAdminToken, null, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        // names a workspace that does not exist: refused the same way
        Assert.Equal(HttpStatusCode.Forbidden, (await api.GetAsync("/api/admin/properties", _factory.BetaAdminToken, null, "no-such-workspace")).StatusCode);
        // a write is refused the same way
        Assert.Equal(HttpStatusCode.Forbidden, (await api.PostAsync("/api/admin/properties", new
        {
            title = "Header Hop", price = 1m, bedrooms = 1, bathrooms = 1, areaSqm = 10.0, city = "Cairo", district = "Giza",
            isPublished = true, isFeatured = false
        }, _factory.BetaAdminToken, null, ApiFactory.AlphaSlug)).StatusCode);
    }

    [Fact]
    public async Task A_token_without_a_workspace_still_reads_only_its_own()
    {
        using var api = new Api(_factory);
        var response = await api.GetAsync("/api/admin/users?pageSize=50", _factory.BetaAdminToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var emails = (await response.BodyAsync()).GetProperty("items").EnumerateArray()
            .Select(u => u.GetProperty("email").GetString()).ToList();
        Assert.Contains(ApiFactory.BetaEmail, emails);
        Assert.DoesNotContain(ApiFactory.AdminEmail, emails);
    }

    [Fact]
    public async Task A_public_request_that_names_no_workspace_is_refused_rather_than_answered_from_a_default()
    {
        // No X-Tenant header, and an address that names no workspace either - the way a caller arrives when it
        // reaches the API through a proxy or an IP. Before the resolver stopped guessing, this answered 200 with the
        // default workspace's catalogue, so any caller could read a workspace by leaving the header off.
        using (var client = _factory.Client())
        {
            var unnamed = await client.GetAsync("/api/properties");
            Assert.Equal(HttpStatusCode.NotFound, unnamed.StatusCode);
            Assert.Contains("No workspace was named", await unnamed.Content.ReadAsStringAsync());
        }

        using var api = new Api(_factory);

        // The two ways of naming one still work, and they are answered from the workspace that was named.
        var byHeader = await api.GetAsync("/api/properties", tenantHeader: ApiFactory.AlphaSlug);
        var byAddress = await api.GetAsync("/api/properties", slug: ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, byHeader.StatusCode);
        Assert.Equal(HttpStatusCode.OK, byAddress.StatusCode);
        Assert.NotEmpty((await byAddress.BodyAsync()).GetProperty("items").EnumerateArray());

        // A named workspace that does not exist is refused too, rather than falling back to one that does.
        var unknown = await api.GetAsync("/api/properties", tenantHeader: "no-such-workspace");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }
}
