using System.Security.Claims;
using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain.Validation;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Advertising;
using Enhance.Api.Features.Media;
using Enhance.Api.Features.Permissions;
using Enhance.Api.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Projects;

public sealed record ProjectSummaryDto(Guid Id, string Slug, string Name, string? Description, string City, string District,
    string Status, DateOnly? CompletionDate, bool IsFeatured, string? CoverUrl, string? CoverLqip, int PropertyCount,
    Guid? DeveloperId = null, string? DeveloperName = null, string? DeveloperSlug = null);

public sealed record ProjectDetailDto(Guid Id, string Slug, string Name, string? Description, string City, string District,
    string? Developer, DateOnly? CompletionDate, string Status, bool IsPublished, bool IsFeatured,
    IReadOnlyList<MediaDto> Media, IReadOnlyList<PropertyBriefDto> Properties, DateTimeOffset UpdatedAt,
    Guid? DeveloperId = null, string? DeveloperSlug = null);

public sealed record PropertyBriefDto(Guid Id, string Slug, string Title, decimal Price, string Currency, int Bedrooms, double AreaSqm, string? CoverUrl);

/// <summary>One tick in the list: whether this project belongs in the workspace's VIP set.</summary>
public sealed record ProjectVipRequest(bool IsVip);

public sealed record ProjectUpsertRequest(string Name, string? Description, string City, string District, string? Developer,
    DateOnly? CompletionDate, string? Status, bool IsPublished, bool IsFeatured, string? Slug,
    string? ApprovalReference = null, string? ApprovalAuthority = null,
    double? Latitude = null, double? Longitude = null, string? ImageUrl = null, Guid? DeveloperId = null);

/// <summary>What the back office sees about a project, including whether it may be advertised and why not.</summary>
public sealed record ProjectAdminDto(Guid Id, string Slug, string Name, string? Description, string City, string District,
    string? Developer, string Status, bool IsPublished, bool IsFeatured, DateOnly? CompletionDate, int PropertyCount,
    string? ApprovalReference, string? ApprovalAuthority, bool IsAdvertisable, string? NotAdvertisableReason,
    double? Latitude, double? Longitude, string? ImageUrl, bool IsVip, Guid? DeveloperId = null, string? DeveloperSlug = null);

public static class ProjectEndpoints
{
    public static IEndpointRouteBuilder MapProjectEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/projects").WithTags("Projects");

        group.MapGet("/", async (AppDbContext db, IStorageService storage, LanguageCatalog languages, HttpContext http,
            CancellationToken ct, bool? featured = null, string? city = null, string? lang = null,
            string? developer = null) =>
        {
            var (language, _) = await languages.ResolveAsync(lang, http.Request.Headers.AcceptLanguage, ct);
            var defaultLanguage = await languages.DefaultCodeAsync(ct);
            var loc = await Localizer.LoadAsync(db, language, defaultLanguage, new[] { "project" }, ct);

            var query = db.Projects.AsNoTracking().Include(p => p.Media).Include(p => p.Properties)
                .Include(p => p.DeveloperCompany).Where(p => p.IsPublished);
            if (featured.HasValue) query = query.Where(p => p.IsFeatured == featured.Value);
            if (!string.IsNullOrWhiteSpace(city)) query = query.Where(p => p.City == city);
            // The developer filter takes the record's slug, so "palm-hills" finds every project under that company
            // however the name was typed into any one of them.
            if (!string.IsNullOrWhiteSpace(developer))
                query = query.Where(p => p.DeveloperCompany != null && p.DeveloperCompany.Slug == developer.Trim());

            var projects = await query.OrderByDescending(p => p.CreatedAt).ToListAsync(ct);
            return Results.Ok(projects.Select(p => ToSummary(p, loc, storage)).ToList());
        })
        .WithName("ListProjects")
        .AllowAnonymous();

        group.MapGet("/{slug}", async (string slug, AppDbContext db, IStorageService storage, LanguageCatalog languages,
            HttpContext http, CancellationToken ct, string? lang = null) =>
        {
            var (language, _) = await languages.ResolveAsync(lang, http.Request.Headers.AcceptLanguage, ct);
            var defaultLanguage = await languages.DefaultCodeAsync(ct);
            var loc = await Localizer.LoadAsync(db, language, defaultLanguage, new[] { "project", "property" }, ct);

            var project = await db.Projects.AsNoTracking()
                .Include(p => p.Media).ThenInclude(m => m.Variants)
                .Include(p => p.Properties).ThenInclude(p => p.Media)
                .Include(p => p.DeveloperCompany)
                .FirstOrDefaultAsync(p => p.Slug == slug, ct);
            if (project is null || !project.IsPublished) return ApiResults.NotFound($"Project '{slug}' was not found.");

            var key = project.Id.ToString();
            var properties = project.Properties.Where(p => p.IsPublished)
                .OrderByDescending(p => p.IsFeatured).ThenBy(p => p.Price)
                .Select(p =>
                {
                    var cover = p.Media.OrderByDescending(m => m.IsCover).ThenBy(m => m.SortOrder).FirstOrDefault();
                    return new PropertyBriefDto(p.Id, p.Slug, loc.T("property", p.Id.ToString(), "title", p.Title), p.Price, p.Currency,
                        p.Bedrooms, p.AreaSqm, cover is null ? null : storage.PublicUrl(cover.StorageKey));
                }).ToList();

            var dto = new ProjectDetailDto(project.Id, project.Slug,
                loc.T("project", key, "name", project.Name),
                loc.T("project", key, "description", project.Description),
                project.City, project.District,
                project.DeveloperCompany?.Name ?? project.Developer, project.CompletionDate,
                project.Status.ToString().ToLowerInvariant(), project.IsPublished, project.IsFeatured,
                project.Media.OrderBy(m => m.SortOrder).Select(m => MediaMapper.ToDto(m, storage)).ToList(),
                properties, project.UpdatedAt, project.DeveloperId, project.DeveloperCompany?.Slug);

            return Results.Ok(dto);
        })
        .WithName("GetProject")
        .AllowAnonymous();

        // Admin and Manager may knock, and the listings component decides whether this Manager may come in. The
        // Admin holds it without a row saying so, so the Admin path is unchanged.
        var admin = app.MapGroup("/admin/projects").WithTags("Admin: Projects").RequireAuthorization("Manager")
            .RequireComponent(ComponentRegistry.AdminListings);

        admin.MapGet("/", async (AppDbContext db, CancellationToken ct, Guid? developerId = null) =>
        {
            IQueryable<Project> query = db.Projects.AsNoTracking()
                .Include(p => p.Properties)
                .Include(p => p.DeveloperCompany);
            if (developerId.HasValue) query = query.Where(p => p.DeveloperId == developerId.Value);

            var projects = await query.OrderByDescending(p => p.CreatedAt).ToListAsync(ct);
            return Results.Ok(projects.Select(ToAdmin).ToList());
        })
        .WithName("ListProjectsAdmin");

        admin.MapPost("/", async (ProjectUpsertRequest request, AppDbContext db,
            Enhance.Api.Infrastructure.Subscriptions.EntitlementService entitlements, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Name)) return ApiResults.BadRequest("Name is required.");
            if (string.IsNullOrWhiteSpace(request.City)) return ApiResults.BadRequest("City is required.");

            var limitReached = await entitlements.DenyReasonAsync(Enhance.Api.Infrastructure.Subscriptions.PlanLimit.Projects, 1, ct);
            if (limitReached is not null) return ApiResults.Forbidden(limitReached);

            var developer = await ResolveDeveloperAsync(db, request.DeveloperId, ct);
            if (developer.Error is not null) return developer.Error;

            var slug = await Slugger.UniqueAsync(
                Slugger.Create(string.IsNullOrWhiteSpace(request.Slug) ? request.Name : request.Slug, "project"),
                async candidate => await db.Projects.AnyAsync(p => p.Slug == candidate, ct));

            var project = new Project
            {
                Slug = slug,
                Name = request.Name.Trim(),
                Description = request.Description,
                City = request.City.Trim(),
                District = request.District?.Trim() ?? string.Empty,
                Latitude = request.Latitude,
                Longitude = request.Longitude,
                ImageUrl = string.IsNullOrWhiteSpace(request.ImageUrl) ? null : request.ImageUrl.Trim(),
                Developer = developer.Record?.Name ?? request.Developer,
                DeveloperId = developer.Record?.Id,
                CompletionDate = request.CompletionDate,
                Status = Enum.TryParse<ProjectStatus>(request.Status, true, out var status) ? status : ProjectStatus.Selling,
                IsPublished = request.IsPublished,
                IsFeatured = request.IsFeatured,
                ApprovalReference = Clean(request.ApprovalReference),
                ApprovalAuthority = Clean(request.ApprovalAuthority)
            };
            db.Projects.Add(project);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/projects/{project.Slug}", new { project.Id, project.Slug });
        })
        // Adding a development is the second ability an admin hands a manager while the owner is away.
        .RequireComponent(ComponentRegistry.AdminProjectsCreate);

        // The VIP mark on a project, set on its own for the same reason as on a unit: a tick must not carry a form.
        admin.MapPatch("/{id:guid}/vip", async (Guid id, ProjectVipRequest request, AppDbContext db, CancellationToken ct) =>
        {
            var project = await db.Projects.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (project is null) return ApiResults.NotFound("Project not found.");
            project.IsVip = request.IsVip;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        })
        .WithName("SetProjectVip");

        admin.MapPut("/{id:guid}", async (Guid id, ProjectUpsertRequest request, AppDbContext db, CancellationToken ct) =>
        {
            var project = await db.Projects.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (project is null) return ApiResults.NotFound("Project not found.");

            // The same fields the create route asks for, so a partial body is a 400 rather than a null dereference.
            var errors = new FieldErrors()
                .Length("name", request.Name, RuleSet.NameMin, RuleSet.NameMax)
                .Length("city", request.City, RuleSet.NameMin, RuleSet.NameMax)
                .Custom("description", request.Description is { Length: > 4000 }, "description must be at most 4000 characters.")
                .Code("name", "project.name_length",
                    new Dictionary<string, object?> { ["min"] = RuleSet.NameMin, ["max"] = RuleSet.NameMax })
                .Code("city", "project.city_length",
                    new Dictionary<string, object?> { ["min"] = RuleSet.NameMin, ["max"] = RuleSet.NameMax })
                .Code("description", "project.description_length", new Dictionary<string, object?> { ["max"] = 4000 });
            if (errors.Any) return errors.Problem();

            project.Name = request.Name!.Trim();
            project.Description = request.Description;
            project.City = request.City!.Trim();
            project.District = request.District?.Trim() ?? string.Empty;
            project.Latitude = request.Latitude;
            project.Longitude = request.Longitude;
            project.ImageUrl = string.IsNullOrWhiteSpace(request.ImageUrl) ? null : request.ImageUrl.Trim();
            var developer = await ResolveDeveloperAsync(db, request.DeveloperId, ct);
            if (developer.Error is not null) return developer.Error;
            project.DeveloperId = developer.Record?.Id;
            project.Developer = developer.Record?.Name ?? request.Developer;
            project.CompletionDate = request.CompletionDate;
            if (Enum.TryParse<ProjectStatus>(request.Status, true, out var status)) project.Status = status;
            project.IsPublished = request.IsPublished;
            project.IsFeatured = request.IsFeatured;
            project.ApprovalReference = Clean(request.ApprovalReference);
            project.ApprovalAuthority = Clean(request.ApprovalAuthority);
            project.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        // A project carries commercial history: its units, its enquiries, what the buyer was told. Deleting it
        // hides it and frees the slug, and the admin deleted-records screen can put it back.
        admin.MapDelete("/{id:guid}", async (Guid id, AppDbContext db, ClaimsPrincipal user, CancellationToken ct) =>
        {
            var project = await db.Projects.FindAsync(new object?[] { id }, ct);
            if (project is null) return ApiResults.NotFound("Project not found.");

            var units = await db.Properties.CountAsync(p => p.ProjectId == id, ct);
            project.Slug = SoftDelete.FreedSlug(project.Slug, project.Id);
            project.MarkDeleted(Actor(user), units > 0 ? $"Project deleted; {units} unit(s) kept under it." : null);
            project.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        return app;
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>
    /// The developer a project names, or a refusal when the id is not one of this workspace's records. A project may
    /// still be saved with free text and no record, which is what every project written before records existed is.
    /// </summary>
    private static async Task<(Developer? Record, IResult? Error)> ResolveDeveloperAsync(AppDbContext db, Guid? id,
        CancellationToken ct)
    {
        if (id is null) return (null, null);
        var record = await db.Developers.FirstOrDefaultAsync(d => d.Id == id.Value, ct);
        return record is null
            ? (null, ApiResults.BadRequest("developerId is not a developer record in this workspace."))
            : (record, null);
    }

    private static ProjectAdminDto ToAdmin(Project p)
    {
        var (advertisable, reason) = AdvertisableRule.Evaluate(p.ApprovalReference, p.ApprovalAuthority);
        return new ProjectAdminDto(p.Id, p.Slug, p.Name, p.Description, p.City, p.District,
            p.DeveloperCompany?.Name ?? p.Developer,
            p.Status.ToString().ToLowerInvariant(), p.IsPublished, p.IsFeatured, p.CompletionDate, p.Properties.Count,
            p.ApprovalReference, p.ApprovalAuthority, advertisable, reason, p.Latitude, p.Longitude, p.ImageUrl, p.IsVip,
            p.DeveloperId, p.DeveloperCompany?.Slug);
    }

    private static ProjectSummaryDto ToSummary(Project p, Localizer loc, IStorageService storage)
    {
        var key = p.Id.ToString();
        // A cover in the media collection wins; a project with none falls back to its own stored photograph.
        var cover = p.Media.OrderByDescending(m => m.IsCover).ThenBy(m => m.SortOrder).FirstOrDefault();
        var coverUrl = cover is null ? p.ImageUrl : storage.PublicUrl(cover.StorageKey);
        var description = loc.T("project", key, "description", p.Description);
        return new ProjectSummaryDto(p.Id, p.Slug, loc.T("project", key, "name", p.Name),
            string.IsNullOrWhiteSpace(description) ? null : (description.Length > 180 ? description[..180].TrimEnd() + "..." : description),
            p.City, p.District, p.Status.ToString().ToLowerInvariant(), p.CompletionDate, p.IsFeatured,
            coverUrl, cover?.Lqip, p.Properties.Count,
            p.DeveloperId, p.DeveloperCompany?.Name ?? p.Developer, p.DeveloperCompany?.Slug);
    }

    private static Guid? Actor(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
}
