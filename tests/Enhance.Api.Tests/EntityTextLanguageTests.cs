using System.Net;
using System.Text.Json;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// A unit, a project and a developer each carry a per-language title and description in the Translation rows, and the
/// public reads resolve the reader's language before they answer.
///
/// <para>Two things are worth holding here. The first is that a translation is actually read: a row written in Arabic
/// comes back in Arabic when the reader asks for Arabic. The second matters more, because it is the failure a buyer
/// sees in the first minute - a record with no translation in the reader's language must come back with its own
/// stored text, not with an empty title. The localizer's last argument is the row's own text, which looks like it
/// covers that; these tests are what make it a fact rather than a shape in the code.</para>
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class EntityTextLanguageTests
{
    private readonly ApiFactory _factory;

    public EntityTextLanguageTests(ApiFactory factory) => _factory = factory;

    private const string ArabicUnit = "فيلا مارينا";
    private const string ArabicProject = "مشروع بالم هايتس";
    private const string ArabicDeveloper = "شركة النخيل للتطوير";

    private async Task<Guid> CreateUnitAsync(Api api, string title, string slug)
    {
        var created = await api.PostAsync("/api/admin/properties", new
        {
            title, slug, description = "A unit on the water", type = "villa", status = "available",
            price = 3_500_000m, currency = "EGP", bedrooms = 4, bathrooms = 3, areaSqm = 320.0,
            city = "Cairo", district = "New Cairo", isPublished = true, isFeatured = false,
            features = new[] { "Garden" }
        }, _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        return (await created.BodyAsync()).GetProperty("id").GetGuid();
    }

    private async Task<Guid> CreateProjectAsync(Api api, string name, string slug, Guid? developerId = null)
    {
        var created = await api.PostAsync("/api/admin/projects", new
        {
            name, slug, description = "A development on the coast", city = "Cairo", district = "New Cairo",
            status = "selling", isPublished = true, isFeatured = false, developerId
        }, _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        return (await created.BodyAsync()).GetProperty("id").GetGuid();
    }

    private async Task<Guid> CreateDeveloperAsync(Api api, string name)
    {
        var created = await api.PostAsync("/api/admin/developers", new { name, description = "A developer" },
            _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        return (await created.BodyAsync()).GetProperty("id").GetGuid();
    }

    /// <summary>Writes one Translation row the way the content screens do: a namespace, the record's id, a field.</summary>
    private void Translate(Guid entityId, string ns, string field, string value)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var tenantId = db.Properties.Select(p => p.TenantId).First();
        db.Translations.Add(new Translation
        {
            TenantId = tenantId,
            LanguageCode = "ar",
            Namespace = ns,
            EntityKey = entityId.ToString(),
            Field = field,
            Value = value
        });
        db.SaveChanges();
    }

    private static async Task<JsonElement> ItemsAsync(Api api, string path)
    {
        var response = await api.GetAsync(path, slug: ApiFactory.AlphaSlug);
        Assert.True(response.IsSuccessStatusCode, await response.TextAsync());
        var body = await response.BodyAsync();
        return body.ValueKind == JsonValueKind.Array ? body.Clone() : body.GetProperty("items").Clone();
    }

    private static string? Find(JsonElement items, Guid id, string field) =>
        items.EnumerateArray()
            .Where(item => item.GetProperty("id").GetGuid() == id)
            .Select(item => item.GetProperty(field).GetString())
            .FirstOrDefault();

    [Fact]
    public async Task A_translated_unit_and_project_read_in_the_readers_language()
    {
        using var api = new Api(_factory);
        var tag = Guid.NewGuid().ToString("N")[..6];
        var unit = await CreateUnitAsync(api, $"Marina Villa {tag}", $"marina-villa-{tag}");
        var project = await CreateProjectAsync(api, $"Palm Heights {tag}", $"palm-heights-{tag}");

        Translate(unit, "property", "title", ArabicUnit);
        Translate(project, "project", "name", ArabicProject);

        var arabicUnits = await ItemsAsync(api, "/api/properties?pageSize=50&lang=ar");
        Assert.Equal(ArabicUnit, Find(arabicUnits, unit, "title"));

        var arabicProjects = await ItemsAsync(api, "/api/projects?lang=ar");
        Assert.Equal(ArabicProject, Find(arabicProjects, project, "name"));

        // The same rows in English are untouched: the translation is a second reading, not a replacement.
        var englishUnits = await ItemsAsync(api, "/api/properties?pageSize=50&lang=en");
        Assert.Equal($"Marina Villa {tag}", Find(englishUnits, unit, "title"));
    }

    /// <summary>
    /// A translation can be taken away, and the record reads as itself again.
    ///
    /// The read side falls back to the row's own text, but nothing could reach that fallback once a wrong
    /// translation existed: the batch POST writes and overwrites, and there was no delete. This proves the removal
    /// through the same admin route the console calls, and that the public read goes back to the stored title - not
    /// to an empty one, which is the failure a buyer would see.
    /// </summary>
    [Fact]
    public async Task A_translation_can_be_removed_and_the_unit_reads_as_itself_again()
    {
        using var api = new Api(_factory);
        var tag = Guid.NewGuid().ToString("N")[..6];
        var title = $"Removable Villa {tag}";
        var unit = await CreateUnitAsync(api, title, $"removable-villa-{tag}");
        Translate(unit, "property", "title", ArabicUnit);

        var translated = await ItemsAsync(api, "/api/properties?pageSize=50&lang=ar");
        Assert.Equal(ArabicUnit, Find(translated, unit, "title"));

        var listed = await api.GetAsync($"/api/admin/content/translations?language=ar&ns=property&key={unit}",
            _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.True(listed.IsSuccessStatusCode, await listed.TextAsync());
        var rows = await listed.BodyAsync();
        var row = rows.EnumerateArray().Single(r => r.GetProperty("field").GetString() == "title");
        Assert.Equal(ArabicUnit, row.GetProperty("value").GetString());

        var removed = await api.DeleteAsync($"/api/admin/content/translations/{row.GetProperty("id").GetGuid()}",
            _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);

        var after = await ItemsAsync(api, "/api/properties?pageSize=50&lang=ar");
        Assert.Equal(title, Find(after, unit, "title"));

        var again = await api.DeleteAsync($"/api/admin/content/translations/{row.GetProperty("id").GetGuid()}",
            _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    [Fact]
    public async Task A_record_with_no_translation_keeps_its_own_text_rather_than_arriving_empty()
    {
        using var api = new Api(_factory);
        var tag = Guid.NewGuid().ToString("N")[..6];
        var unit = await CreateUnitAsync(api, $"Untranslated Villa {tag}", $"untranslated-villa-{tag}");
        var project = await CreateProjectAsync(api, $"Untranslated Heights {tag}", $"untranslated-heights-{tag}");

        var arabicUnits = await ItemsAsync(api, "/api/properties?pageSize=50&lang=ar");
        var title = Find(arabicUnits, unit, "title");
        Assert.Equal($"Untranslated Villa {tag}", title);
        Assert.False(string.IsNullOrWhiteSpace(title), "An untranslated unit came back with an empty title.");

        var arabicProjects = await ItemsAsync(api, "/api/projects?lang=ar");
        var name = Find(arabicProjects, project, "name");
        Assert.Equal($"Untranslated Heights {tag}", name);
        Assert.False(string.IsNullOrWhiteSpace(name), "An untranslated project came back with an empty name.");
    }

    [Fact]
    public async Task A_developer_reads_in_the_readers_language_and_falls_back_to_its_own_name()
    {
        using var api = new Api(_factory);
        var tag = Guid.NewGuid().ToString("N")[..6];
        var translated = await CreateDeveloperAsync(api, $"Palm Development {tag}");
        var plain = await CreateDeveloperAsync(api, $"Plain Development {tag}");
        Translate(translated, "developer", "name", ArabicDeveloper);

        // The public list only shows developers standing behind a published project, so each gets one.
        await CreateProjectAsync(api, $"Held by translated {tag}", $"held-translated-{tag}", translated);
        await CreateProjectAsync(api, $"Held by plain {tag}", $"held-plain-{tag}", plain);

        var arabic = await ItemsAsync(api, "/api/developers?lang=ar");
        Assert.Equal(ArabicDeveloper, Find(arabic, translated, "name"));
        Assert.Equal($"Plain Development {tag}", Find(arabic, plain, "name"));
    }
}
