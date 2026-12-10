using System.Net;
using Enhance.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The companies behind the projects. A project points at a record instead of a word typed into it, so one spelling
/// is one developer, the filter is exact, and a company with projects behind it is not deleted from under them.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class DeveloperRecordTests
{
    private readonly ApiFactory _factory;

    public DeveloperRecordTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task A_developer_is_created_once_and_a_second_spelling_is_refused()
    {
        using var api = new Api(_factory);
        var name = $"Palm Hills {Guid.NewGuid():N}";

        var created = await api.PostAsync("/api/admin/developers", new { name }, _factory.OperatorToken);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var id = (await created.BodyAsync()).GetProperty("id").GetGuid();

        var duplicate = await api.PostAsync("/api/admin/developers", new { name = name.ToLowerInvariant() },
            _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        var body = await duplicate.BodyAsync();
        Assert.Equal(id, body.GetProperty("developerId").GetGuid());

        var renamed = await api.PutAsync($"/api/admin/developers/{id}", new { name = $"{name} (renamed)" },
            _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.NoContent, renamed.StatusCode);

        var list = await (await api.GetAsync($"/api/admin/developers?q={Uri.EscapeDataString(name)}",
            _factory.OperatorToken)).BodyAsync();
        var row = list.EnumerateArray().First(r => r.GetProperty("id").GetGuid() == id);
        Assert.Equal($"{name} (renamed)", row.GetProperty("name").GetString());
    }

    [Fact]
    public async Task A_project_points_at_a_developer_and_the_filters_follow_it()
    {
        using var api = new Api(_factory);
        var name = $"Orascom {Guid.NewGuid():N}";
        var created = await api.PostAsync("/api/admin/developers", new { name }, _factory.OperatorToken);
        var developerId = (await created.BodyAsync()).GetProperty("id").GetGuid();
        var developerSlug = (await created.BodyAsync()).GetProperty("slug").GetString();

        // A record with no project behind it is offered to the picker but is not on the public site yet.
        var adminBefore = await (await api.GetAsync("/api/admin/developers", _factory.OperatorToken)).BodyAsync();
        Assert.Equal(0, adminBefore.EnumerateArray().First(r => r.GetProperty("id").GetGuid() == developerId)
            .GetProperty("projectCount").GetInt32());
        Assert.DoesNotContain(developerId.ToString(), (await (await api.GetAsync("/api/developers")).BodyAsync()).GetRawText());

        var project = await api.PostAsync("/api/admin/projects", new
        {
            name = $"Orascom Project {Guid.NewGuid():N}", city = "Cairo", district = "New Cairo",
            isPublished = true, isFeatured = false, developerId
        }, _factory.OperatorToken);
        Assert.True(project.IsSuccessStatusCode, await project.TextAsync());
        var projectId = (await project.BodyAsync()).GetProperty("id").GetGuid();
        var projectSlug = (await project.BodyAsync()).GetProperty("slug").GetString();

        var admin = await (await api.GetAsync($"/api/admin/projects?developerId={developerId}",
            _factory.OperatorToken)).BodyAsync();
        var row = admin.EnumerateArray().First(r => r.GetProperty("id").GetGuid() == projectId);
        // The console row keeps the name it always had ("developer") and gains the record it points at.
        Assert.Equal(name, row.GetProperty("developer").GetString());
        Assert.Equal(developerId, row.GetProperty("developerId").GetGuid());
        Assert.Equal(developerSlug, row.GetProperty("developerSlug").GetString());

        // Now that a published project stands behind it, the developer is on the public list and filters the projects.
        var publicDevelopers = await (await api.GetAsync("/api/developers")).BodyAsync();
        var publicRow = publicDevelopers.EnumerateArray().First(r => r.GetProperty("id").GetGuid() == developerId);
        Assert.Equal(1, publicRow.GetProperty("projectCount").GetInt32());

        var publicProjects = await (await api.GetAsync($"/api/projects?developer={developerSlug}")).BodyAsync();
        var publicProject = publicProjects.EnumerateArray().First(r => r.GetProperty("slug").GetString() == projectSlug);
        Assert.Equal(name, publicProject.GetProperty("developerName").GetString());
        Assert.Equal(developerSlug, publicProject.GetProperty("developerSlug").GetString());

        // A company with a project behind it is not deleted from under it.
        var refused = await api.DeleteAsync($"/api/admin/developers/{developerId}", _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("project", await refused.TextAsync());
    }

    [Fact]
    public async Task An_unknown_developer_on_a_project_is_refused_and_an_empty_record_is_deleted()
    {
        using var api = new Api(_factory);
        var ghost = await api.PostAsync("/api/admin/projects", new
        {
            name = $"Ghost Project {Guid.NewGuid():N}", city = "Cairo", district = "New Cairo",
            isPublished = false, isFeatured = false, developerId = Guid.NewGuid()
        }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.BadRequest, ghost.StatusCode);

        var created = await api.PostAsync("/api/admin/developers", new { name = $"Empty Co {Guid.NewGuid():N}" },
            _factory.OperatorToken);
        var id = (await created.BodyAsync()).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent,
            (await api.DeleteAsync($"/api/admin/developers/{id}", _factory.OperatorToken)).StatusCode);
        var list = await (await api.GetAsync("/api/admin/developers", _factory.OperatorToken)).BodyAsync();
        Assert.DoesNotContain(id.ToString(), list.GetRawText());
    }

    [Fact]
    public async Task The_startup_step_turns_a_typed_name_into_one_record_and_a_second_run_changes_nothing()
    {
        using var api = new Api(_factory);
        var name = $"Typed Only {Guid.NewGuid():N}";

        // A project saved with the free-text field alone, the way the console wrote them before this change.
        var created = await api.PostAsync("/api/admin/projects", new
        {
            name = $"Typed Project {Guid.NewGuid():N}", city = "Cairo", district = "New Cairo",
            isPublished = false, isFeatured = false, developer = name
        }, _factory.OperatorToken);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var projectId = (await created.BodyAsync()).GetProperty("id").GetGuid();

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        await DeveloperBackfill.ApplyAsync(db, NullLogger.Instance);

        var record = await db.Developers.IgnoreQueryFilters().FirstAsync(d => d.Name == name);
        var project = await db.Projects.IgnoreQueryFilters().FirstAsync(p => p.Id == projectId);
        Assert.Equal(record.Id, project.DeveloperId);
        // The text someone typed is not rewritten.
        Assert.Equal(name, project.Developer);

        var before = await db.Developers.IgnoreQueryFilters().CountAsync();
        await DeveloperBackfill.ApplyAsync(db, NullLogger.Instance);
        Assert.Equal(before, await db.Developers.IgnoreQueryFilters().CountAsync());
    }
}
