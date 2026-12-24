using System.Globalization;
using System.Security.Claims;
using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Enhance.Api.Features.Permissions;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Developers;

/// <summary>One developer company as the picker and the list need it, with how many projects it stands behind.</summary>
public sealed record DeveloperDto(Guid Id, string Slug, string Name, string? Description, string? Website,
    string? LogoUrl, int ProjectCount);

public sealed record DeveloperUpsertRequest(string Name, string? Description = null, string? Website = null,
    string? LogoUrl = null);

/// <summary>
/// The companies behind the projects. A project names one of these instead of carrying a word typed into it, so
/// "Palm Hills" and "palm hills" are the same developer, the filter is exact, and a developer page can list its
/// projects. The public list only shows developers with a published project; the console list shows every record so
/// a picker can offer one before it has a project.
/// </summary>
public static class DeveloperEndpoints
{
    public static IEndpointRouteBuilder MapDeveloperEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/developers").WithTags("Developers");

        group.MapGet("/", async (AppDbContext db, LanguageCatalog languages, HttpContext http, CancellationToken ct,
            string? q = null, string? lang = null) =>
        {
            // The same three lines the unit and project reads use - resolve the reader's language, take the default,
            // load that namespace once - so the three cannot drift apart into three near-identical resolvers.
            var (language, _) = await languages.ResolveAsync(lang, http.Request.Headers.AcceptLanguage, ct);
            var defaultLanguage = await languages.DefaultCodeAsync(ct);
            var loc = await Localizer.LoadAsync(db, language, defaultLanguage, new[] { "developer" }, ct);

            var query = db.Developers.AsNoTracking().Where(d => d.Projects.Any(p => p.IsPublished));
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(d => EF.Functions.Like(d.Name, $"%{q.Trim()}%"));

            var rows = await query.OrderBy(d => d.Name).Take(200).ToListAsync(ct);
            var counts = await ProjectCountsAsync(db, rows.Select(d => d.Id).ToList(), publishedOnly: true, ct);
            // Ordered by what the reader is reading: a list sorted by the stored English names looks unsorted to
            // somebody reading Arabic.
            var comparer = StringComparer.Create(CultureInfo.GetCultureInfo(loc.Language), ignoreCase: true);
            return Results.Ok(rows.Select(d => ToDto(d, counts, loc)).OrderBy(d => d.Name, comparer).ToList());
        })
        .WithName("ListDevelopers")
        .AllowAnonymous();

        // The console's own list: every record, including one with no project yet, because a picker has to be able to
        // offer a company before its first project exists.
        var admin = app.MapGroup("/admin/developers").WithTags("Admin: Developers").RequireAuthorization("Manager")
            .RequireComponent(ComponentRegistry.AdminListings);

        admin.MapGet("/", async (AppDbContext db, CancellationToken ct, string? q = null) =>
        {
            var query = db.Developers.AsNoTracking();
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(d => EF.Functions.Like(d.Name, $"%{q.Trim()}%"));

            var rows = await query.OrderBy(d => d.Name).Take(500).ToListAsync(ct);
            var counts = await ProjectCountsAsync(db, rows.Select(d => d.Id).ToList(), publishedOnly: false, ct);
            // The console edits the record itself, so it reads the record itself: the stored text, not a translation
            // of it. Empty localizer, the same way the admin unit list reads.
            return Results.Ok(rows.Select(d => ToDto(d, counts, Localizer.Empty)).ToList());
        })
        .WithName("ListDevelopersAdmin");

        admin.MapPost("/", async (DeveloperUpsertRequest request, AppDbContext db, CancellationToken ct) =>
        {
            var errors = Validate(request);
            if (errors is not null) return errors.Problem();

            var name = request.Name.Trim();
            var duplicate = await DuplicateAsync(db, name, null, ct);
            if (duplicate is not null) return DuplicateRefusal(duplicate);

            var developer = new Developer
            {
                Name = name,
                Slug = await Slugger.UniqueAsync(Slugger.Create(name, "developer"),
                    async candidate => await db.Developers.AnyAsync(d => d.Slug == candidate, ct)),
                Description = Clean(request.Description),
                Website = Clean(request.Website),
                LogoUrl = Clean(request.LogoUrl)
            };
            db.Developers.Add(developer);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/admin/developers/{developer.Id}", new { developer.Id, developer.Slug, developer.Name });
        })
        .WithName("CreateDeveloper");

        admin.MapPut("/{id:guid}", async (Guid id, DeveloperUpsertRequest request, AppDbContext db, CancellationToken ct) =>
        {
            var errors = Validate(request);
            if (errors is not null) return errors.Problem();

            var developer = await db.Developers.FirstOrDefaultAsync(d => d.Id == id, ct);
            if (developer is null) return ApiResults.NotFound("Developer not found.");

            var name = request.Name.Trim();
            var duplicate = await DuplicateAsync(db, name, id, ct);
            if (duplicate is not null) return DuplicateRefusal(duplicate);

            developer.Name = name;
            developer.Description = Clean(request.Description);
            developer.Website = Clean(request.Website);
            developer.LogoUrl = Clean(request.LogoUrl);
            developer.UpdatedAt = DateTimeOffset.UtcNow;

            // The slug is not re-derived from a new name: it is the address of the developer's page, and a company
            // that fixes its spelling has not moved. Projects keep the name they were saved with; the record is the
            // source of truth from here on.
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        })
        .WithName("UpdateDeveloper");

        // A company with projects behind it is not deleted: the projects would lose the answer to a question the
        // record exists to answer. Removing the last project first is the way out, and the refusal says so.
        admin.MapDelete("/{id:guid}", async (Guid id, AppDbContext db, ClaimsPrincipal user, CancellationToken ct) =>
        {
            var developer = await db.Developers.FirstOrDefaultAsync(d => d.Id == id, ct);
            if (developer is null) return ApiResults.NotFound("Developer not found.");

            var projects = await db.Projects.CountAsync(p => p.DeveloperId == id, ct);
            if (projects > 0)
                return ApiResults.Conflict(
                    $"{developer.Name} still stands behind {projects} project(s). Move or remove them first, then delete the developer.");

            developer.Slug = SoftDelete.FreedSlug(developer.Slug, developer.Id);
            developer.MarkDeleted(Actor(user));
            developer.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        })
        .WithName("DeleteDeveloper");

        return app;
    }

    private static async Task<Dictionary<Guid, int>> ProjectCountsAsync(AppDbContext db, IReadOnlyList<Guid> ids,
        bool publishedOnly, CancellationToken ct)
    {
        if (ids.Count == 0) return new Dictionary<Guid, int>();
        var query = db.Projects.AsNoTracking().Where(p => p.DeveloperId != null && ids.Contains(p.DeveloperId.Value));
        if (publishedOnly) query = query.Where(p => p.IsPublished);
        return await query.GroupBy(p => p.DeveloperId!.Value)
            .Select(g => new { Id = g.Key, Count = g.Count() })
            .ToDictionaryAsync(row => row.Id, row => row.Count, ct);
    }

    /// <summary>
    /// One developer as a reader sees it. The localizer's fourth argument is the row's own text, so a company with no
    /// translation in the reader's language keeps its name rather than arriving nameless.
    /// </summary>
    private static DeveloperDto ToDto(Developer developer, IReadOnlyDictionary<Guid, int> counts, Localizer loc)
    {
        var key = developer.Id.ToString();
        return new(developer.Id, developer.Slug,
            loc.T("developer", key, "name", developer.Name),
            loc.T("developer", key, "description", developer.Description),
            developer.Website, developer.LogoUrl, counts.GetValueOrDefault(developer.Id));
    }

    private static FieldErrors? Validate(DeveloperUpsertRequest request)
    {
        var errors = new FieldErrors()
            .Length("name", request.Name, RuleSet.NameMin, 160)
            .Custom("description", request.Description is { Length: > 2000 }, "description must be at most 2000 characters.")
            .Custom("website", !IsWebUrl(request.Website), "website must be an http or https address.")
            .Custom("logoUrl", !IsWebUrl(request.LogoUrl), "logoUrl must be an http or https address.");
        return errors.Any ? errors : null;
    }

    private static bool IsWebUrl(string? value) =>
        string.IsNullOrWhiteSpace(value) ||
        (Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) &&
         (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps));

    private static async Task<Developer?> DuplicateAsync(AppDbContext db, string name, Guid? exceptId, CancellationToken ct)
    {
        var wanted = name.ToLowerInvariant();
        return await db.Developers.AsNoTracking()
            .Where(d => d.Id != exceptId && d.Name.ToLower() == wanted)
            .FirstOrDefaultAsync(ct);
    }

    private static IResult DuplicateRefusal(Developer existing) => Results.Problem(
        title: "That developer already exists",
        detail: $"\"{existing.Name}\" is already a developer record. Use it instead of adding a second spelling of the same company.",
        statusCode: StatusCodes.Status409Conflict,
        extensions: new Dictionary<string, object?> { ["developerId"] = existing.Id, ["slug"] = existing.Slug });

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static Guid? Actor(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
}
