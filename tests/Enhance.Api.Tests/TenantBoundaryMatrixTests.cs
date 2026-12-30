using System.Net;
using System.Text.Json;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The tenant boundary over the whole surface rather than a sample of it.
///
/// Two equalities hold this together. Every type in the EF model that implements <see cref="ITenantEntity"/>
/// must appear in the table below, so a tenant-owned table added later fails this test until somebody gives it
/// a case. And every id-taking admin route in the manifest must be covered by the case for its resource, so a
/// route added for an existing resource fails it too.
///
/// Each case then does the thing that matters: a real row that exists in the owner's workspace is addressed
/// with another workspace's session, by its admin and by a manager inside that other workspace, and the answer
/// must be 404 or 403 and never 2xx. A read as the owner afterwards proves the row is untouched.
///
/// A table whose row cannot be produced is not skipped quietly: the test names it, and says whether the API
/// offers no way to create that row (a product fact) or the setup could not create it (a gap here).
/// </summary>
[Collection(TenantBoundaryCollection.Name)]
public sealed class TenantBoundaryMatrixTests
{
    private readonly ApiFactory _factory;

    private static string Diagnostic = "(none)";

    public TenantBoundaryMatrixTests(ApiFactory factory) => _factory = factory;

    /// <summary>
    /// One tenant-owned resource: the entity, the manifest segment its routes live under, and how to obtain an
    /// id that exists in the owner's workspace. <c>Resolve</c> returning null means no row could be produced.
    /// </summary>
    private sealed record Case(string Entity, string[] Segments, Func<Api, ApiFactory, Task<Guid?>> Resolve, string? ListPath = null, Func<Api, ApiFactory, Guid, Task<bool>>? StillThere = null, object? WriteBody = null, bool NoRoute = false);

    private static readonly Case[] Cases =
    {
        new("Property", new[] { "properties" }, (api, f) => FirstFromList(api, f, "/api/admin/properties?pageSize=100"), "/api/admin/properties?pageSize=100"),
        new("Project", new[] { "projects" }, (api, f) => FirstFromList(api, f, "/api/admin/projects?pageSize=100"), "/api/admin/projects?pageSize=100"),
        new("Lead", new[] { "leads" }, async (api, f) =>
        {
            var id = await FirstFromList(api, f, "/api/admin/leads?pageSize=100");
            if (id is not null) return id;
            await api.PostAsync("/api/leads", new { name = "Boundary Visitor", email = $"boundary-{Guid.NewGuid():N}@alpha.local", message = "hello" },
                slug: ApiFactory.AlphaSlug);
            return await FirstFromList(api, f, "/api/admin/leads?pageSize=100");
        }),
        new("EmailCampaign", new[] { "campaigns" }, async (api, f) =>
        {
            var id = await FirstFromList(api, f, "/api/admin/campaigns");
            if (id is not null) return id;
            var created = await api.PostAsync("/api/admin/campaigns",
                new { name = $"Boundary {Guid.NewGuid():N}", subject = "Boundary", htmlBody = "<p>x</p>", audience = "everyone" },
                f.OperatorToken, ApiFactory.AlphaSlug);
            return created.IsSuccessStatusCode ? IdOf(await created.BodyAsync()) : null;
        }, "/api/admin/campaigns"),
        new("UploadSession", new[] { "uploads" }, async (api, f) =>
        {
            var created = await api.PostAsync("/api/admin/uploads",
                new { fileName = "boundary.jpg", contentType = "image/jpeg", sizeBytes = 4096 }, f.OperatorToken, ApiFactory.AlphaSlug);
            return created.IsSuccessStatusCode ? IdOf(await created.BodyAsync()) : null;
        }),
        new("MediaAsset", new[] { "media" }, (api, f) => FirstFromList(api, f, "/api/admin/media"), "/api/admin/media"),
        new("Contract", new[] { "contracts" }, async (api, f) =>
        {
            var id = await FirstFromList(api, f, "/api/admin/contracts");
            if (id is not null) return id;
            var property = await FirstFromList(api, f, "/api/admin/properties?pageSize=100");
            if (property is null) return null;
            var created = await api.PostAsync("/api/admin/contracts", new
            {
                propertyId = property, type = "sale", status = "draft", sellerName = "Boundary Seller",
                buyerName = "Boundary Buyer", totalAmount = 1000m, currency = "EGP", issueDate = "2026-12-20"
            }, f.OperatorToken, ApiFactory.AlphaSlug);
            return created.IsSuccessStatusCode ? IdOf(await created.BodyAsync()) : null;
        }),
        new("ContractDocument", new[] { "contracts/documents" }, async (api, f) =>
        {
            var contract = await FirstFromList(api, f, "/api/admin/contracts");
            if (contract is null) return null;
            // A document freezes the workspace's own contract wording, so the wording has to exist first.
            await api.PutAsync("/api/admin/contracts/template",
                new { type = "sale", languageCode = "en", body = "Seller: {{sellerName}} Buyer: {{buyerName}} Total: {{totalAmount}}" },
                f.OperatorToken, ApiFactory.AlphaSlug);
            var created = await api.PostAsync($"/api/admin/contracts/{contract}/documents", new { language = "en" },
                f.OperatorToken, ApiFactory.AlphaSlug);
            return created.IsSuccessStatusCode ? IdOf(await created.BodyAsync()) : null;
        }),
        new("Team", new[] { "teams" }, async (api, f) =>
        {
            var id = await FirstFromList(api, f, "/api/admin/teams");
            if (id is not null) return id;
            var created = await api.PostAsync("/api/admin/teams", new { name = "Boundary Team" }, f.OperatorToken, ApiFactory.AlphaSlug);
            return created.IsSuccessStatusCode ? IdOf(await created.BodyAsync()) : null;
        }),
        new("Developer", new[] { "developers" }, async (api, f) =>
        {
            var id = await FirstFromList(api, f, "/api/admin/developers");
            if (id is not null) return id;
            var created = await api.PostAsync("/api/admin/developers",
                new { name = "Boundary Developer", description = "Boundary", website = (string?)null, logoUrl = (string?)null },
                f.OperatorToken, ApiFactory.AlphaSlug);
            return created.IsSuccessStatusCode ? IdOf(await created.BodyAsync()) : null;
        }, WriteBody: new { name = "Boundary Developer", description = "Boundary", website = (string?)null, logoUrl = (string?)null }),
        new("Viewing", new[] { "appointments", "viewings" }, async (api, f) =>
        {
            var id = await FirstFromList(api, f, "/api/admin/appointments");
            if (id is not null) return id;
            var property = await FirstFromList(api, f, "/api/admin/properties?pageSize=100");
            if (property is null) return null;
            var availability = await api.GetAsync($"/api/viewings/availability?propertyId={property}", slug: ApiFactory.AlphaSlug);
            Diagnostic = $"availability={(int)availability.StatusCode}";
            if (!availability.IsSuccessStatusCode) return null;
            var slots = await availability.BodyAsync();
            if (!slots.TryGetProperty("slots", out var list) || list.ValueKind != JsonValueKind.Array) return null;
            var slot = list.EnumerateArray().FirstOrDefault(s =>
                s.TryGetProperty("available", out var free) && free.GetBoolean() &&
                s.TryGetProperty("startsAt", out _));
            Diagnostic += $" slots={list.GetArrayLength()}";
            if (slot.ValueKind == JsonValueKind.Undefined) return null;
            // The picker is anonymous, so it answers for the unit's own diary; the booking then also has to fit the
            // advisor the routing gives it, who may be booked elsewhere at that hour. So a slot the picker offered can
            // come back 409 with the times that would work, and the fixture takes one of those. Without this the row
            // could not be produced at all when the first offered slot happened to clash, which is what made this test
            // depend on the hour it ran and on what the seed had already booked.
            var startsAt = slot.GetProperty("startsAt").GetString();
            HttpResponseMessage? booked = null;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                booked = await api.PostAsync("/api/viewings", new
                {
                    propertyId = property, name = "Boundary Visitor", email = $"view-{Guid.NewGuid():N}@alpha.local",
                    phone = "+201000000000", startsAt, notes = (string?)null
                }, slug: ApiFactory.AlphaSlug);
                if (booked.IsSuccessStatusCode) break;
                if ((int)booked.StatusCode != 409) break;
                var refusal = await booked.BodyAsync();
                if (!refusal.TryGetProperty("alternatives", out var next) || next.ValueKind != JsonValueKind.Array) break;
                var alternative = next.EnumerateArray().Select(a => a.GetString()).FirstOrDefault(a => a is not null);
                if (alternative is null) break;
                startsAt = alternative;
            }
            Diagnostic += $" booked={(int)booked!.StatusCode} {await booked.TextAsync()}";
            return booked.IsSuccessStatusCode ? IdOf(await booked.BodyAsync()) : null;
        }, "/api/admin/appointments"),
        new("NavItem", new[] { "content/nav" }, (api, f) => FirstFromList(api, f, "/api/admin/content/nav"), "/api/admin/content/nav",
            WriteBody: new { label = "Boundary", url = "/boundary", sortOrder = 99, isPublished = false }),
        new("SiteSection", new[] { "content/sections" }, async (api, f) =>
        {
            var pages = await api.GetAsync("/api/admin/content/pages", f.OperatorToken, ApiFactory.AlphaSlug);
            if (!pages.IsSuccessStatusCode) return null;
            var rows = await pages.BodyAsync();
            var slug = rows.ValueKind == JsonValueKind.Array
                ? rows.EnumerateArray().Select(r => r.TryGetProperty("slug", out var s) ? s.GetString() : null).FirstOrDefault(s => s is not null)
                : null;
            if (slug is null) return null;
            var page = await api.GetAsync($"/api/admin/content/pages/{slug}", f.OperatorToken, ApiFactory.AlphaSlug);
            if (!page.IsSuccessStatusCode) return null;
            var body = await page.BodyAsync();
            if (!body.TryGetProperty("sections", out var sections) || sections.ValueKind != JsonValueKind.Array) return null;
            var first = sections.EnumerateArray().FirstOrDefault(s => s.TryGetProperty("id", out _));
            return first.ValueKind == JsonValueKind.Undefined ? null : IdOf(first);
        }, StillThere: async (api, f, id) =>
        {
            var pages = await api.GetAsync("/api/admin/content/pages", f.OperatorToken, ApiFactory.AlphaSlug);
            if (!pages.IsSuccessStatusCode) return false;
            var rows = await pages.BodyAsync();
            foreach (var row in rows.EnumerateArray())
            {
                if (!row.TryGetProperty("slug", out var slug) || slug.GetString() is not { } name) continue;
                var page = await api.GetAsync($"/api/admin/content/pages/{name}", f.OperatorToken, ApiFactory.AlphaSlug);
                if (!page.IsSuccessStatusCode) continue;
                var body = await page.BodyAsync();
                if (!body.TryGetProperty("sections", out var list) || list.ValueKind != JsonValueKind.Array) continue;
                if (list.EnumerateArray().Any(x => x.TryGetProperty("id", out var sid) && sid.TryGetGuid(out var g) && g == id))
                    return true;
            }
            return false;
        }),
        new("ComponentPermission", new[] { "permissions" }, async (api, f) =>
        {
            var written = await api.PutAsync("/api/admin/permissions/",
                new { componentKey = "admin.users", roleName = "Manager", userId = (Guid?)null, isVisible = true },
                f.OperatorToken, ApiFactory.AlphaSlug);
            if (!written.IsSuccessStatusCode) return null;
            var listed = await api.GetAsync("/api/admin/permissions", f.OperatorToken, ApiFactory.AlphaSlug);
            if (!listed.IsSuccessStatusCode) return null;
            var body = await listed.BodyAsync();
            if (!body.TryGetProperty("overrides", out var rows) || rows.ValueKind != JsonValueKind.Array) return null;
            var row = rows.EnumerateArray().FirstOrDefault(r =>
                r.TryGetProperty("componentKey", out var key) && key.GetString() == "admin.users");
            return row.ValueKind == JsonValueKind.Undefined ? null : IdOf(row);
        }, StillThere: async (api, f, id) =>
        {
            var listed = await api.GetAsync("/api/admin/permissions", f.OperatorToken, ApiFactory.AlphaSlug);
            if (!listed.IsSuccessStatusCode) return false;
            var body = await listed.BodyAsync();
            if (!body.TryGetProperty("overrides", out var rows) || rows.ValueKind != JsonValueKind.Array) return false;
            return rows.EnumerateArray().Any(r => r.TryGetProperty("id", out var rid) && rid.TryGetGuid(out var g) && g == id);
        }),
        new("AppUser", new[] { "users" }, (api, f) => FirstFromList(api, f, "/api/admin/users"), "/api/admin/users"),

        // No id-taking route exists for these. The test below proves that rather than assuming it.
        new("ContractTemplate", new[] { "contracts/template" }, (_, _) => Task.FromResult<Guid?>(null), NoRoute: true),
        new("EmailRecipient", new[] { "emailrecipient" }, (_, _) => Task.FromResult<Guid?>(null), NoRoute: true),
        new("EmailSuppression", new[] { "emailsuppression" }, (_, _) => Task.FromResult<Guid?>(null), NoRoute: true),
        new("LeadAssignment", new[] { "leadassignment" }, (_, _) => Task.FromResult<Guid?>(null), NoRoute: true),
        new("MediaVariant", new[] { "mediavariant" }, (_, _) => Task.FromResult<Guid?>(null), NoRoute: true),
        new("PasswordResetToken", new[] { "passwordresettoken" }, (_, _) => Task.FromResult<Guid?>(null), NoRoute: true),
        new("PropertyFeature", new[] { "propertyfeature" }, (_, _) => Task.FromResult<Guid?>(null), NoRoute: true),
        new("SectionItem", new[] { "content/sections/items" }, (_, _) => Task.FromResult<Guid?>(null)),   // addressed by itemId under its section
        new("SitePage", new[] { "content/pages" }, (_, _) => Task.FromResult<Guid?>(null), NoRoute: true),
        new("SiteSetting", new[] { "content/settings" }, (_, _) => Task.FromResult<Guid?>(null), NoRoute: true),
        new("Subscription", new[] { "subscription" }, (_, _) => Task.FromResult<Guid?>(null), NoRoute: true),
        // A translation is keyed by namespace and entity key, not by an id - but it can be addressed by its own id
        // since DELETE /api/admin/content/translations/{id} exists, so it gets a real row rather than the no-route
        // claim. The row is written for one of alpha's own units, in Arabic, and read back from the list route.
        new("Translation", new[] { "content/translations" }, async (api, f) =>
        {
            var property = await FirstFromList(api, f, "/api/admin/properties?pageSize=100");
            if (property is null) return null;
            await api.PostAsync("/api/admin/content/translations", new
            {
                translations = new[]
                {
                    new { languageCode = "ar", @namespace = "property", entityKey = property.Value.ToString(), field = "title", value = "عنوان الحدود" }
                }
            }, f.OperatorToken, ApiFactory.AlphaSlug);
            var listed = await api.GetAsync($"/api/admin/content/translations?ns=property&key={property}",
                f.OperatorToken, ApiFactory.AlphaSlug);
            if (!listed.IsSuccessStatusCode) return null;
            var rows = await listed.BodyAsync();
            var row = rows.EnumerateArray().FirstOrDefault(r =>
                r.TryGetProperty("field", out var field) && field.GetString() == "title");
            return row.ValueKind == JsonValueKind.Undefined ? null : row.GetProperty("id").GetGuid();
        })
    };

    /// <summary>Tables addressed by something other than a guid id, so the id-route claims do not apply.</summary>
    private static readonly string[] AddressedByAnotherKey = { "ContractDocument", "SitePage", "SectionItem" };

    [Fact]
    public void Every_tenant_owned_table_has_a_case()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var tenantOwned = db.Model.GetEntityTypes()
            .Select(t => t.ClrType)
            .Where(t => typeof(ITenantEntity).IsAssignableFrom(t) && !t.IsAbstract)
            .Select(t => t.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        var covered = Cases.Select(c => c.Entity).OrderBy(n => n, StringComparer.Ordinal).ToList();
        var uncovered = tenantOwned.Except(covered).ToList();
        var invented = covered.Except(tenantOwned).ToList();

        Assert.True(uncovered.Count == 0, "Tenant-owned tables with no boundary case: " + string.Join(", ", uncovered));
        Assert.True(invented.Count == 0, "Cases naming a type that is not tenant-owned: " + string.Join(", ", invented));
    }

    [Fact]
    public void Every_id_route_is_covered_by_its_resource_case()
    {
        var idRoutes = RouteManifest.All
            .Where(r => r.Template.StartsWith("/api/admin/", StringComparison.Ordinal))
            .Where(r => r.Template.Contains("{id:guid}", StringComparison.Ordinal))
            .Where(r => r.Template.Count(ch => ch == '{') == 1)
            .Select(r => r.Template)
            .ToList();

        Assert.NotEmpty(idRoutes);
        var segments = Cases.SelectMany(c => c.Segments).ToList();
        var uncovered = idRoutes
            .Where(t => !segments.Any(s => t.StartsWith("/api/admin/" + s + "/", StringComparison.Ordinal)))
            .ToList();

        Assert.True(uncovered.Count == 0,
            "Id-taking admin routes whose resource has no boundary case: " + string.Join(", ", uncovered));
    }

    [Fact]
    public void A_resource_with_no_id_route_really_has_none()
    {
        foreach (var c in Cases.Where(c => c.NoRoute && AddressedByAnotherKey.All(k => k != c.Entity)))
        {
            var segment = "/api/admin/" + c.Segments[0];
            var route = RouteManifest.All.FirstOrDefault(r => r.Template.Contains('{')
                && (r.Template.StartsWith(segment + "/", StringComparison.Ordinal) || r.Template == segment));
            if (route is null) continue;
            // Only a guid id counts as an id route here; the ones that take another key are named separately.
            Assert.False(route.Template.Contains("{id:guid}", StringComparison.Ordinal),
                $"{c.Entity} is listed without an id route, but the manifest exposes {route.Method} {route.Template}.");
        }
    }

    [Fact]
    public async Task Every_case_is_refused_across_the_boundary_and_leaves_the_row_untouched()
    {
        var problems = new List<string>();
        using var api = new Api(_factory);
        var (betaManager, managerError) = await BetaManagerTokenAsync(api);
        if (betaManager is null) problems.Add($"no manager could be created inside the beta workspace, so the manager leg was not run: {managerError}");

        foreach (var c in Cases)
        {
            var routes = RouteManifest.All
                .Where(r => c.Segments.Any(seg => r.Template.StartsWith("/api/admin/" + seg + "/", StringComparison.Ordinal)))
                .Where(r => r.Template.Contains("{id:guid}", StringComparison.Ordinal) && r.Template.Count(ch => ch == '{') == 1)
                .ToList();

            // No route takes this row's id: the claim is "no route exposes it", proved by the coverage test above,
            // not "it was refused". Nothing to call here.
            if (routes.Count == 0) continue;

            var id = await c.Resolve(api, _factory);
            if (id is null)
            {
                problems.Add($"{c.Entity}: no row could be produced, so the boundary was not exercised [{Diagnostic}]");
                continue;
            }

            var row = await ReadRowAsync(api, c, id.Value);

            foreach (var route in routes)
            {
                var path = route.Template.Replace("{id:guid}", id.Value.ToString());
                object? body = route.Method is "PUT" or "PATCH" or "POST"
                    ? path.EndsWith("/test", StringComparison.Ordinal)
                        ? new { to = "boundary@beta.local" }
                        : c.WriteBody ?? (object?)row ?? new { }
                    : null;

                foreach (var (who, token) in new[] { ("beta admin", _factory.BetaAdminToken), ("beta manager", betaManager) })
                {
                    if (token is null) continue;
                    var response = await api.SendAsync(new HttpMethod(route.Method), path, body, token, ApiFactory.BetaSlug);
                    var code = (int)response.StatusCode;
                    if (code != 404 && code != 403)
                        problems.Add($"{route.Method} {path} answered {code} to the {who}, expected 404 or 403");
                }
            }

            if (!await RowStillExistsAsync(api, c, id.Value))
                problems.Add($"{c.Entity} {id} is gone after the attempts, so a row was changed");
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    /// <summary>
    /// The three tables addressed by something other than a guid id: a document by documentId, a section item by
    /// itemId under its section, and a page by slug. They cannot go through the id loop above, so each one is
    /// called on its own route with another workspace's session, and the row is read back from the database.
    /// </summary>
    [Fact]
    public async Task A_resource_addressed_by_another_key_is_refused_too()
    {
        var problems = new List<string>();
        using var api = new Api(_factory);
        var (betaManager, _) = await BetaManagerTokenAsync(api);

        // A contract document, frozen from the workspace's own wording.
        var contract = await FirstFromList(api, _factory, "/api/admin/contracts");
        if (contract is not null)
        {
            await api.PutAsync("/api/admin/contracts/template",
                new { type = "sale", languageCode = "en", body = "Seller: {{sellerName}} Buyer: {{buyerName}}" },
                _factory.OperatorToken, ApiFactory.AlphaSlug);
            var made = await api.PostAsync($"/api/admin/contracts/{contract}/documents", new { language = "en" },
                _factory.OperatorToken, ApiFactory.AlphaSlug);
            var documentId = made.IsSuccessStatusCode ? IdOf(await made.BodyAsync()) : null;
            if (documentId is null)
                problems.Add("ContractDocument: no document could be created, so its route was not exercised");
            else
                await RefuseAsync(api, problems, betaManager, "ContractDocument", HttpMethod.Get,
                    $"/api/admin/contracts/documents/{documentId}", null, "ContractDocument", documentId.Value);
        }

        // A section item, under the first section of the first page.
        var section = await FirstSectionAsync(api, _factory);
        if (section is null)
        {
            problems.Add("SectionItem: no section could be read, so its route was not exercised");
        }
        else
        {
            var made = await api.PostAsync($"/api/admin/content/sections/{section.Value.Section}/items",
                new { title = "Boundary item", body = "x", sortOrder = 99, isPublished = false },
                _factory.OperatorToken, ApiFactory.AlphaSlug);
            var itemId = made.IsSuccessStatusCode ? IdOf(await made.BodyAsync()) : null;
            if (itemId is null)
                problems.Add("SectionItem: no item could be created, so its route was not exercised");
            else
                await RefuseAsync(api, problems, betaManager, "SectionItem", HttpMethod.Put,
                    $"/api/admin/content/sections/{section.Value.Section}/items/{itemId}",
                    new { title = "Hijacked", body = "x", sortOrder = 1, isPublished = true }, "SectionItem", itemId.Value);
        }

        // A page, by slug. Every workspace is given its own home and offering pages, and no route creates a page,
        // so a slug that exists only in one workspace cannot be made. The boundary is proved the other way: the
        // same slug read from each workspace must resolve to that workspace's own row, never to the other's.
        var slug = await FirstPageSlugAsync(api, _factory);
        if (slug is null) problems.Add("SitePage: no page slug could be read, so its route was not exercised");
        else
        {
            var alpha = await api.GetAsync($"/api/admin/content/pages/{slug}", _factory.OperatorToken, ApiFactory.AlphaSlug);
            var beta = await api.GetAsync($"/api/admin/content/pages/{slug}", _factory.BetaAdminToken, ApiFactory.BetaSlug);
            if (!alpha.IsSuccessStatusCode || !beta.IsSuccessStatusCode)
                problems.Add($"SitePage: '{slug}' could not be read on both workspaces ({(int)alpha.StatusCode} and {(int)beta.StatusCode})");
            else
            {
                var alphaId = IdOf(await alpha.BodyAsync());
                var betaId = IdOf(await beta.BodyAsync());
                if (alphaId is null || betaId is null || alphaId == betaId)
                    problems.Add($"SitePage: '{slug}' resolved to the same row on both workspaces ({alphaId}), so the slug is not scoped");
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    private async Task RefuseAsync(Api api, List<string> problems, string? betaManager, string label,
        HttpMethod method, string path, object? body, string entity, Guid id)
    {
        foreach (var (who, token) in new[] { ("beta admin", _factory.BetaAdminToken), ("beta manager", betaManager) })
        {
            if (token is null) continue;
            var response = await api.SendAsync(method, path, body, token, ApiFactory.BetaSlug);
            var code = (int)response.StatusCode;
            if (code != 404 && code != 403)
                problems.Add($"{method} {path} answered {code} to the {who}, expected 404 or 403");
        }

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var type = db.Model.GetEntityTypes().FirstOrDefault(t => t.ClrType.Name == entity);
        if (type?.GetTableName() is { } table)
        {
            var open = db.Database.IsSqlite() ? "\"" : "[";
            var close = db.Database.IsSqlite() ? "\"" : "]";
            var count = await db.Database.SqlQueryRaw<int>(
                $"SELECT COUNT(*) AS {open}Value{close} FROM {open}{table}{close} WHERE {open}Id{close} = {{0}}", id).FirstAsync();
            if (count == 0) problems.Add($"{label} {id} is gone after the attempts, so a row was changed");
        }
    }

    private static async Task<(Guid Section, Guid Page)?> FirstSectionAsync(Api api, ApiFactory f)
    {
        var pages = await api.GetAsync("/api/admin/content/pages", f.OperatorToken, ApiFactory.AlphaSlug);
        if (!pages.IsSuccessStatusCode) return null;
        var rows = await pages.BodyAsync();
        foreach (var row in rows.EnumerateArray())
        {
            if (!row.TryGetProperty("slug", out var slug) || slug.GetString() is not { } name) continue;
            var page = await api.GetAsync($"/api/admin/content/pages/{name}", f.OperatorToken, ApiFactory.AlphaSlug);
            if (!page.IsSuccessStatusCode) continue;
            var body = await page.BodyAsync();
            if (!body.TryGetProperty("sections", out var list) || list.ValueKind != JsonValueKind.Array) continue;
            foreach (var section in list.EnumerateArray())
                if (section.TryGetProperty("id", out var sid) && sid.TryGetGuid(out var g))
                    return (g, Guid.Empty);
        }
        return null;
    }

    private static async Task<string?> FirstPageSlugAsync(Api api, ApiFactory f)
    {
        var pages = await api.GetAsync("/api/admin/content/pages", f.OperatorToken, ApiFactory.AlphaSlug);
        if (!pages.IsSuccessStatusCode) return null;
        var rows = await pages.BodyAsync();
        foreach (var row in rows.EnumerateArray())
            if (row.TryGetProperty("slug", out var slug)) return slug.GetString();
        return null;
    }

    private async Task<JsonElement?> ReadRowAsync(Api api, Case c, Guid id)
    {
        var response = await api.GetAsync($"/api/admin/{c.Segments[0]}/{id}", _factory.OperatorToken, ApiFactory.AlphaSlug);
        return response.IsSuccessStatusCode ? await response.BodyAsync() : null;
    }

    /// <summary>
    /// The row is still there, read straight from the database the application is using. A list read can
    /// paginate a row off page one and report it gone when nothing touched it, which is a false alarm, not a
    /// finding. Where the table cannot be read this way the item route is used instead.
    /// </summary>
    private async Task<bool> RowStillExistsAsync(Api api, Case c, Guid id)
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var entity = db.Model.GetEntityTypes().FirstOrDefault(t => t.ClrType.Name == c.Entity);
            if (entity?.GetTableName() is { } table)
            {
                var open = db.Database.IsSqlite() ? "\"" : "[";
                var close = db.Database.IsSqlite() ? "\"" : "]";
                var sql = $"SELECT COUNT(*) AS {open}Value{close} FROM {open}{table}{close} WHERE {open}Id{close} = {{0}}";
                // No fallback on purpose. Degrading to a list read is what produced a false "gone" earlier,
                // and a survival check that quietly weakens itself is not a survival check: if this cannot
                // run, the test fails and says why.
                var count = await db.Database.SqlQueryRaw<int>(sql, id).FirstAsync();
                return count > 0;
            }
        }

        if (c.StillThere is not null) return await c.StillThere(api, _factory, id);
        var response = await api.GetAsync($"/api/admin/{c.Segments[0]}/{id}", _factory.OperatorToken, ApiFactory.AlphaSlug);
        if (response.IsSuccessStatusCode) return true;
        if (c.ListPath is null) return false;
        var list = await api.GetAsync(c.ListPath, _factory.OperatorToken, ApiFactory.AlphaSlug);
        if (!list.IsSuccessStatusCode) return false;
        var body = await list.BodyAsync();
        var rows = body.ValueKind == JsonValueKind.Array
            ? body.EnumerateArray().ToList()
            : body.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array
                ? items.EnumerateArray().ToList()
                : new List<JsonElement>();
        return rows.Any(r => r.TryGetProperty("id", out var other) && other.TryGetGuid(out var g) && g == id);
    }

    /// <summary>
    /// A manager inside the second workspace, created once. The email is unique across the platform, so a second
    /// test asking for the same account signs in rather than creating it again.
    /// </summary>
    private async Task<(string? Token, string? Error)> BetaManagerTokenAsync(Api api)
    {
        const string email = "manager@beta.local";
        var existing = await api.PostAsync("/api/auth/login", new { email, password = ApiFactory.MemberPassword }, slug: ApiFactory.BetaSlug);
        if (existing.IsSuccessStatusCode)
        {
            var signedIn = await existing.BodyAsync();
            if (signedIn.TryGetProperty("token", out var known)) return (known.GetString(), null);
        }

        var created = await api.PostAsync("/api/admin/users", new
        {
            email, fullName = "Beta Manager", password = ApiFactory.MemberPassword, role = "Manager"
        }, _factory.BetaAdminToken, ApiFactory.BetaSlug);
        if (!created.IsSuccessStatusCode)
            return (null, $"creating the account answered {(int)created.StatusCode}: {(await created.TextAsync())}".Trim());

        var login = await api.PostAsync("/api/auth/login", new { email, password = ApiFactory.MemberPassword }, slug: ApiFactory.BetaSlug);
        if (!login.IsSuccessStatusCode)
            return (null, $"signing the account in answered {(int)login.StatusCode}: {(await login.TextAsync())}".Trim());
        var body = await login.BodyAsync();
        return body.TryGetProperty("token", out var token) ? (token.GetString(), null) : (null, "the sign-in answer carried no token");
    }

    private static async Task<Guid?> FirstFromList(Api api, ApiFactory factory, string listPath)
    {
        var response = await api.GetAsync(listPath, factory.OperatorToken, ApiFactory.AlphaSlug);
        if (!response.IsSuccessStatusCode) return null;
        var body = await response.BodyAsync();
        var rows = body.ValueKind == JsonValueKind.Array
            ? body.EnumerateArray().ToList()
            : body.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array
                ? items.EnumerateArray().ToList()
                : new List<JsonElement>();
        foreach (var row in rows)
            if (row.TryGetProperty("id", out var id) && id.TryGetGuid(out var guid))
                return guid;
        return null;
    }

    private static Guid? IdOf(JsonElement body)
    {
        if (body.TryGetProperty("id", out var id) && id.TryGetGuid(out var guid)) return guid;
        return null;
    }
}

/// <summary>
/// Its own fixture, not the suite's: this class writes rows the rest of the suite counts - a manager in the
/// second workspace, a permission override, a campaign, a team, a developer, a contract and its wording, a
/// booking, a section item. Sharing the suite's database made ten other tests read this class's litter
/// (a "Boundary item" hero title, a manager nobody else created, a catalogue permission that was never asked
/// for). A separate collection gives it a separate application and a separate database file, so it can create
/// whatever it needs and nothing outside it can see any of it.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TenantBoundaryCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "tenant-boundary";
}
