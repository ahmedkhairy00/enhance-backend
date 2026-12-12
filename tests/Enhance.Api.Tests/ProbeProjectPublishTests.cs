using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// A project has to be able to go from draft to published, and to appear on the public site when it does.
///
/// This is a round trip and not a field check, because the defect the acceptance run found was exactly that: the
/// screen saved, the API answered, and the project never appeared. Both ways in are covered, published at creation and
/// published by an edit afterwards.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ProjectPublishTests
{
    private readonly ApiFactory _factory;
    public ProjectPublishTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task A_project_can_be_created_published_and_published_by_a_later_edit()
    {
        using var api = new Api(_factory);
        var tag = Guid.NewGuid().ToString("N")[..6];
        var body = new
        {
            name = $"Probe {tag}", description = "probe", city = "Cairo", district = "New Cairo",
            status = "Available", isPublished = true, isFeatured = false, completionDate = (string?)null,
            developer = (string?)null, slug = $"probe-{tag}"
        };

        var created = await api.PostAsync("/api/admin/projects", body, _factory.AlphaAdminToken, ApiFactory.AlphaSlug);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());

        var adminList = await api.GetAsync("/api/admin/projects", _factory.AlphaAdminToken, ApiFactory.AlphaSlug);
        var adminRaw = await adminList.TextAsync();
        Assert.Contains($"Probe {tag}", adminRaw);

        var publicList = await api.GetAsync("/api/projects", null, ApiFactory.AlphaSlug);
        var publicRaw = await publicList.TextAsync();
        Assert.Contains($"Probe {tag}", publicRaw);

        // The flow the acceptance run used: save unpublished, then tick published and save again.
        var draft = new
        {
            name = $"Probe2 {tag}", description = "probe", city = "Cairo", district = "New Cairo",
            status = "Available", isPublished = false, isFeatured = false, completionDate = (string?)null,
            developer = (string?)null, slug = $"probe2-{tag}"
        };
        var made = await api.PostAsync("/api/admin/projects", draft, _factory.AlphaAdminToken, ApiFactory.AlphaSlug);
        Assert.True(made.IsSuccessStatusCode, await made.TextAsync());
        var id = (await made.BodyAsync()).GetProperty("id").GetGuid();

        var ticked = new
        {
            name = $"Probe2 {tag}", description = "probe", city = "Cairo", district = "New Cairo",
            status = "Available", isPublished = true, isFeatured = false, completionDate = (string?)null,
            developer = (string?)null, slug = $"probe2-{tag}"
        };
        var saved = await api.PutAsync($"/api/admin/projects/{id}", ticked, _factory.AlphaAdminToken, ApiFactory.AlphaSlug);
        Assert.True(saved.IsSuccessStatusCode, await saved.TextAsync());

        // There is no admin detail route for a project; the list is where a screen reads the flag back.
        var afterAdmin = await api.GetAsync("/api/admin/projects", _factory.AlphaAdminToken, ApiFactory.AlphaSlug);
        var rows = (await afterAdmin.BodyAsync()).EnumerateArray().ToList();
        var row = Assert.Single(rows.Where(r => r.GetProperty("id").GetGuid() == id));
        Assert.True(row.GetProperty("isPublished").GetBoolean());

        var afterPublic = await api.GetAsync("/api/projects", null, ApiFactory.AlphaSlug);
        Assert.Contains($"Probe2 {tag}", await afterPublic.TextAsync());
    }
}
