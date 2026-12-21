using System.Security.Claims;
using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Infrastructure.Storage;
using Enhance.Api.Features.Media;
using Enhance.Api.Features.Permissions;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Properties;

public static class PropertyEndpoints
{
    public static IEndpointRouteBuilder MapPropertyEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/properties").WithTags("Properties");

        group.MapGet("/", async (AppDbContext db, IStorageService storage, LanguageCatalog languages, HttpContext http,
            string? q, string? type, string? status, string? city, decimal? minPrice, decimal? maxPrice, int? beds,
            CancellationToken ct, bool? featured, string? sort, int page = 1, int pageSize = 12, string? lang = null,
            string? category = null) =>
        {
            var (language, _) = await languages.ResolveAsync(lang, http.Request.Headers.AcceptLanguage, ct);
            var defaultLanguage = await languages.DefaultCodeAsync(ct);
            var loc = await Localizer.LoadAsync(db, language, defaultLanguage, new[] { "property" }, ct);

            var query = db.Properties.AsNoTracking()
                .Include(p => p.Media).ThenInclude(m => m.Variants)
                .Include(p => p.Project)
                .Where(p => p.IsPublished && p.Status != ListingStatus.Draft);

            if (!string.IsNullOrWhiteSpace(q))
            {
                var term = q.Trim();
                query = query.Where(p => EF.Functions.Like(p.Title, $"%{term}%") || EF.Functions.Like(p.City, $"%{term}%") || EF.Functions.Like(p.District, $"%{term}%"));
            }
            if (!string.IsNullOrWhiteSpace(type) && Enum.TryParse<PropertyType>(type, true, out var parsedType))
                query = query.Where(p => p.Type == parsedType);
            if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<ListingStatus>(status, true, out var parsedStatus))
                query = query.Where(p => p.Status == parsedStatus);
            // An unknown category is a 400 rather than a filter that silently matches nothing: a saved search with a
            // typo in it should say so.
            if (!string.IsNullOrWhiteSpace(category))
            {
                var normalizedCategory = PropertyCategories.Normalize(category);
                if (normalizedCategory is null)
                    return ApiResults.Coded(StatusCodes.Status400BadRequest, "Bad request",
                        $"category must be one of {PropertyCategories.Joined}.", "property.category_not_allowed",
                        new Dictionary<string, object?> { ["allowed"] = PropertyCategories.Joined });
                query = query.Where(p => p.Category == normalizedCategory);
            }
            if (!string.IsNullOrWhiteSpace(city))
                query = query.Where(p => p.City == city);
            if (minPrice.HasValue) query = query.Where(p => p.Price >= minPrice.Value);
            if (maxPrice.HasValue) query = query.Where(p => p.Price <= maxPrice.Value);
            if (beds.HasValue) query = query.Where(p => p.Bedrooms >= beds.Value);
            if (featured.HasValue) query = query.Where(p => p.IsFeatured == featured.Value);

            query = sort switch
            {
                "price-asc" => query.OrderBy(p => p.Price),
                "price-desc" => query.OrderByDescending(p => p.Price),
                "area" => query.OrderByDescending(p => p.AreaSqm),
                _ => query.OrderByDescending(p => p.CreatedAt)
            };

            var (currentPage, size, skip) = Paging.Normalize(page, pageSize);
            var total = await query.CountAsync(ct);
            var items = await query.Skip(skip).Take(size).ToListAsync(ct);

            var mapped = items.Select(p => ToSummary(p, loc, storage)).ToList();
            return Results.Ok(new PagedResult<PropertySummaryDto>(mapped, currentPage, size, total));
        })
        .WithName("ListProperties")
        .AllowAnonymous();

        group.MapGet("/{slug}", async (string slug, AppDbContext db, IStorageService storage, LanguageCatalog languages,
            HttpContext http, CancellationToken ct, string? lang = null) =>
        {
            var (language, _) = await languages.ResolveAsync(lang, http.Request.Headers.AcceptLanguage, ct);
            var defaultLanguage = await languages.DefaultCodeAsync(ct);
            var loc = await Localizer.LoadAsync(db, language, defaultLanguage, new[] { "property" }, ct);

            var property = await db.Properties.AsNoTracking()
                .Include(p => p.Media).ThenInclude(m => m.Variants)
                .Include(p => p.Features)
                .Include(p => p.Project)
                .Include(p => p.Agent)
                .FirstOrDefaultAsync(p => p.Slug == slug, ct);

            if (property is null || !property.IsPublished)
                return ApiResults.Coded(StatusCodes.Status404NotFound, "Not found",
                    $"Property '{slug}' was not found.", "property.not_found",
                    new Dictionary<string, object?> { ["slug"] = slug });

            return Results.Ok(BuildDetail(property, loc, storage));
        })
        .WithName("GetProperty")
        .AllowAnonymous();

        // Admin and Manager may knock; the component decides whether this particular Manager may come in. The Admin
        // holds admin.listings without a row saying so, so the Admin path is exactly what it was.
        var admin = app.MapGroup("/admin/properties").WithTags("Admin: Properties").RequireAuthorization("Manager")
            .RequireComponent("admin.properties")
            .RequireComponent(ComponentRegistry.AdminListings);

        // Reading the catalogue is its own question, and a broker's answer to it is yes: they sell what the workspace
        // lists, they quote it on the phone, and they name the unit on the contract they write. Writing stays where it
        // was - the Manager policy and both listing components - so this widens what a Sales account may read and
        // nothing else.
        var adminRead = app.MapGroup("/admin/properties").WithTags("Admin: Properties").RequireAuthorization("Staff")
            .RequireComponent(ComponentRegistry.AdminListingsRead);

        adminRead.MapGet("/", async (AppDbContext db, IStorageService storage, CancellationToken ct, int page = 1,
            int pageSize = 20, string? category = null) =>
        {
            var (currentPage, size, skip) = Paging.Normalize(page, pageSize);
            IQueryable<Property> query = db.Properties.AsNoTracking()
                .Include(p => p.Media).ThenInclude(m => m.Variants)
                .Include(p => p.Project);
            // An unknown category is a 400 here too, so a typo in a filter says so instead of listing everything.
            if (!string.IsNullOrWhiteSpace(category))
            {
                var normalizedCategory = PropertyCategories.Normalize(category);
                if (normalizedCategory is null)
                    return ApiResults.Coded(StatusCodes.Status400BadRequest, "Bad request",
                        $"category must be one of {PropertyCategories.Joined}.", "property.category_not_allowed",
                        new Dictionary<string, object?> { ["allowed"] = PropertyCategories.Joined });
                query = query.Where(p => p.Category == normalizedCategory);
            }
            query = query.OrderByDescending(p => p.CreatedAt);
            var total = await query.CountAsync(ct);
            var items = await query.Skip(skip).Take(size).ToListAsync(ct);
            var loc = Localizer.Empty;
            return Results.Ok(new PagedResult<PropertyAdminSummaryDto>(items.Select(p => ToAdminSummary(p, loc, storage)).ToList(), currentPage, size, total));
        });

        // The editor reads one unit in full, including a unit that is not published yet, which the public read
        // deliberately hides. Without this a draft could be saved once and never opened again.
        adminRead.MapGet("/{id:guid}", async (Guid id, AppDbContext db, IStorageService storage, CancellationToken ct) =>
        {
            var property = await db.Properties.AsNoTracking()
                .Include(p => p.Media).ThenInclude(m => m.Variants)
                .Include(p => p.Features)
                .Include(p => p.Project)
                .Include(p => p.Agent)
                .FirstOrDefaultAsync(p => p.Id == id, ct);

            if (property is null) return ApiResults.Coded(StatusCodes.Status404NotFound, "Not found",
                "Property not found.", "property.not_found");
            return Results.Ok(BuildDetail(property, Localizer.Empty, storage));
        });

        admin.MapPost("/", async (PropertyUpsertRequest request, AppDbContext db,
            Enhance.Api.Infrastructure.Subscriptions.EntitlementService entitlements,
            Enhance.Api.Features.Ownership.UnitRegister register,
            Enhance.Api.Infrastructure.Tenancy.TenantContext tenant, CancellationToken ct) =>
        {
            var validation = Validate(request);
            if (validation is not null) return validation;

            // The appointment is the permission, so the only units a listing may point at are the ones this company
            // holds a live appointment on. The picker hides the rest; this refuses the id when it arrives from
            // somewhere else.
            Enhance.Api.Features.Ownership.UnitRegister.LinkTarget? link = null;
            if (request.UnitId is { } wanted)
            {
                var target = await register.LinkTargetAsync(tenant.TenantId, wanted, DateTimeOffset.UtcNow, ct);
                if (!target.Ok) return ApiResults.Coded(StatusCodes.Status409Conflict, "Conflict",
                    target.Refusal!.Message, "property.unit_not_linkable");
                link = target.Value;
            }

            // The plan refusal carries the numbers behind it, so the screen can say it in the reader's language.
            var denied = await entitlements.DenialAsync(Enhance.Api.Infrastructure.Subscriptions.PlanLimit.Properties, 1, ct);
            if (denied is not null)
                return ApiResults.Coded(StatusCodes.Status403Forbidden, "Forbidden", denied.Message, denied.Code, denied.Parameters);

            var slug = await Slugger.UniqueAsync(
                Slugger.Create(string.IsNullOrWhiteSpace(request.Slug) ? request.Title : request.Slug, "property"),
                async candidate => await db.Properties.AnyAsync(p => p.Slug == candidate, ct));

            var property = new Property
            {
                Slug = slug,
                Title = request.Title.Trim(),
                Description = request.Description,
                Type = Enum.TryParse<PropertyType>(request.Type, true, out var type) ? type : PropertyType.Apartment,
                Category = PropertyCategories.Normalize(request.Category),
                Status = Enum.TryParse<ListingStatus>(request.Status, true, out var status) ? status : ListingStatus.Draft,
                Bedrooms = request.Bedrooms,
                Bathrooms = request.Bathrooms,
                AreaSqm = request.AreaSqm,
                ParkingSpaces = request.ParkingSpaces,
                Floor = request.Floor,
                City = request.City.Trim(),
                District = request.District.Trim(),
                Address = request.Address,
                Latitude = request.Latitude,
                Longitude = request.Longitude,
                ProjectId = request.ProjectId,
                AgentId = request.AgentId,
                IsPublished = request.IsPublished,
                IsFeatured = request.IsFeatured,
                // The owner's number is the fact: a listing attached to a unit carries it from the moment it is attached.
                UnitId = link?.UnitId,
                Price = link?.AskingPrice ?? request.Price,
                Currency = link?.Currency ?? (string.IsNullOrWhiteSpace(request.Currency) ? "EGP" : request.Currency)
            };

            if (request.Features is { Length: > 0 })
            {
                var order = 0;
                foreach (var label in request.Features.Where(f => !string.IsNullOrWhiteSpace(f)))
                    property.Features.Add(new PropertyFeature { Label = label.Trim(), SortOrder = order++ });
            }

            db.Properties.Add(property);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/properties/{property.Slug}", new { property.Id, property.Slug });
        });

        // The VIP mark is the admin's own judgement about a unit, so it is set on its own rather than through the
        // whole form: a tick in the list must not be able to change a price or a publication state.
        admin.MapPatch("/{id:guid}/vip", async (Guid id, PropertyVipRequest request, AppDbContext db, CancellationToken ct) =>
        {
            var property = await db.Properties.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (property is null) return ApiResults.Coded(StatusCodes.Status404NotFound, "Not found",
                "Property not found.", "property.not_found");
            property.IsVip = request.IsVip;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        })
        .WithName("SetPropertyVip");

        admin.MapPut("/{id:guid}", async (Guid id, PropertyUpsertRequest request, AppDbContext db,
            Enhance.Api.Features.Ownership.UnitRegister register,
            Enhance.Api.Infrastructure.Tenancy.TenantContext tenant, CancellationToken ct) =>
        {
            var validation = Validate(request);
            if (validation is not null) return validation;

            var property = await db.Properties.Include(p => p.Features).FirstOrDefaultAsync(p => p.Id == id, ct);
            if (property is null) return ApiResults.Coded(StatusCodes.Status404NotFound, "Not found",
                "Property not found.", "property.not_found");

            // A listing linked to an owner's unit is not the company's number, and the appointment is the only
            // permission to publish it. Both checks are skipped for a listing with no unit, which is every listing that
            // existed before the owner side, so nothing that worked before is switched off by this.
            if (property.UnitId is { } linkedUnit)
            {
                // A request that changes the link is carrying the price of the unit it names, and the block below puts
                // that number on the listing: checking the submitted price here would refuse the very link that is
                // being asked for. The price rule applies to a listing that stays attached to the unit it has.
                var relinking = request.UnitId is { } named && named != Guid.Empty && named != property.UnitId;

                if (!relinking && await register.AskingPriceAsync(linkedUnit, ct) is { } askingPrice
                    && request.Price != askingPrice)
                    return ApiResults.Coded(StatusCodes.Status409Conflict, "Conflict",
                        $"The asking price of this unit is set by its owner, and it is {askingPrice:0.##} {property.Currency}. " +
                        "Ask the owner for a change instead of editing it here.",
                        "property.unit_price_owned",
                        new Dictionary<string, object?>
                        {
                            ["price"] = askingPrice, ["currency"] = property.Currency
                        });

                if (request.IsPublished && !property.IsPublished &&
                    !await register.MayPublishAsync(tenant.TenantId, linkedUnit, DateTimeOffset.UtcNow, ct))
                    return ApiResults.Coded(StatusCodes.Status409Conflict, "Conflict",
                        "A unit is published while an appointment to it is live. Ask the owner to appoint you.",
                        "property.unit_not_appointed");
            }

            property.Title = request.Title.Trim();
            property.Description = request.Description;
            if (Enum.TryParse<PropertyType>(request.Type, true, out var type)) property.Type = type;
            property.Category = PropertyCategories.Normalize(request.Category);
            if (Enum.TryParse<ListingStatus>(request.Status, true, out var status)) property.Status = status;
            property.Price = request.Price;
            property.Currency = string.IsNullOrWhiteSpace(request.Currency) ? property.Currency : request.Currency;
            property.Bedrooms = request.Bedrooms;
            property.Bathrooms = request.Bathrooms;
            property.AreaSqm = request.AreaSqm;
            property.ParkingSpaces = request.ParkingSpaces;
            property.Floor = request.Floor;
            property.City = request.City.Trim();
            property.District = request.District.Trim();
            property.Address = request.Address;
            property.Latitude = request.Latitude;
            property.Longitude = request.Longitude;
            property.ProjectId = request.ProjectId;
            property.AgentId = request.AgentId;
            property.IsPublished = request.IsPublished;
            property.IsFeatured = request.IsFeatured;

            // Attaching, changing or clearing the unit. Clearing touches nothing else: the listing keeps the price and
            // the publication state it had, because unlinking is a decision about the link and not about the advert.
            // Attaching carries the owner's number onto the listing, because that number is the fact it shows.
            // A payload that says nothing about the unit leaves the link alone, which is what every console edit does
            // today. Clearing it is said on purpose, with an empty guid, so an edit cannot unlink a listing by omission.
            if (request.UnitId is { } wanted && wanted != property.UnitId)
            {
                if (wanted == Guid.Empty)
                {
                    property.UnitId = null;
                }
                else
                {
                    var target = await register.LinkTargetAsync(tenant.TenantId, wanted, DateTimeOffset.UtcNow, ct);
                    if (!target.Ok) return ApiResults.Coded(StatusCodes.Status409Conflict, "Conflict",
                    target.Refusal!.Message, "property.unit_not_linkable");

                    property.UnitId = target.Value!.UnitId;
                    property.Price = target.Value.AskingPrice;
                    property.Currency = target.Value.Currency;
                }
            }
            property.UpdatedAt = DateTimeOffset.UtcNow;

            if (!string.IsNullOrWhiteSpace(request.Slug) && request.Slug != property.Slug)
            {
                property.Slug = await Slugger.UniqueAsync(Slugger.Create(request.Slug, "property"),
                    async candidate => await db.Properties.AnyAsync(p => p.Slug == candidate && p.Id != property.Id, ct));
            }

            await db.SaveChangesAsync(ct);

            // Features are replaced in a round trip of their own, with the old rows deleted straight in the database.
            // Marking the loaded rows deleted and adding the new labels through the navigation made the tracker emit
            // an UPDATE for a row it had just deleted, so every edit that carried features failed with a concurrency
            // error. Nothing here needs the change tracker: the parent is already saved.
            if (request.Features is not null)
            {
                await db.PropertyFeatures.Where(f => f.PropertyId == property.Id).ExecuteDeleteAsync(ct);
                // Those rows are gone in the database, but the copies the query loaded are still tracked: clearing the
                // navigation would mark them deleted, and the next save would try to delete rows that no longer exist.
                foreach (var tracked in db.ChangeTracker.Entries<PropertyFeature>()
                             .Where(e => e.Entity.PropertyId == property.Id).ToList())
                {
                    tracked.State = EntityState.Detached;
                }


                property.Features.Clear();

                var order = 0;
                var rows = request.Features
                    .Where(f => !string.IsNullOrWhiteSpace(f))
                    .Select(label => new PropertyFeature
                    {
                        PropertyId = property.Id,
                        TenantId = property.TenantId,
                        Label = label.Trim(),
                        SortOrder = order++
                    })
                    .ToList();
                db.PropertyFeatures.AddRange(rows);
                await db.SaveChangesAsync(ct);
            }

            return Results.NoContent();
        });

        // Deleting a unit must not leave a buyer waiting at the door: every viewing that has not happened yet is
        // cancelled here, with the reason on the viewing, and stays cancelled if the unit is restored later.
        admin.MapDelete("/{id:guid}", async (Guid id, AppDbContext db, ClaimsPrincipal user, CancellationToken ct) =>
        {
            var property = await db.Properties.FindAsync(new object?[] { id }, ct);
            if (property is null) return ApiResults.NotFound("Property not found.");

            var now = DateTimeOffset.UtcNow;
            var upcoming = await db.Viewings
                .Where(v => v.PropertyId == id && v.StartsAt >= now &&
                            (v.Status == ViewingStatus.Requested || v.Status == ViewingStatus.Confirmed))
                .ToListAsync(ct);
            foreach (var viewing in upcoming)
            {
                viewing.Status = ViewingStatus.Cancelled;
                viewing.StatusReason = "The unit was removed from the market.";
                viewing.DecidedAt = now;
            }

            property.Slug = SoftDelete.FreedSlug(property.Slug, property.Id);
            property.MarkDeleted(Actor(user), upcoming.Count > 0
                ? $"Unit deleted; {upcoming.Count} upcoming viewing(s) cancelled and the buyers still need to be told."
                : null);
            property.UpdatedAt = now;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        return app;
    }

    /// <summary>
    /// The rules a listing must pass before it is stored, in the standard refusal shape every other endpoint uses:
    /// a sentence per field under <c>errors</c> and, beside it, the stable code and values a translated screen
    /// composes its own words from.
    /// </summary>
    private static IResult? Validate(PropertyUpsertRequest request)
    {
        var errors = new FieldErrors();

        if (string.IsNullOrWhiteSpace(request.Title))
            errors.Custom("title", true, "Title is required.").Code("title", "property.title_required");
        else if (request.Title.Length > 240)
            errors.Custom("title", true, "Title must be 240 characters or fewer.")
                .Code("title", "property.title_too_long", new Dictionary<string, object?> { ["max"] = 240 });

        if (request.Price < 0)
            errors.Custom("price", true, "Price cannot be negative.").Code("price", "property.price_negative");

        if (request.Bedrooms < 0)
            errors.Custom("bedrooms", true, "Bedrooms and bathrooms cannot be negative.")
                .Code("bedrooms", "property.count_negative");
        if (request.Bathrooms < 0)
            errors.Custom("bathrooms", true, "Bedrooms and bathrooms cannot be negative.")
                .Code("bathrooms", "property.count_negative");

        if (request.AreaSqm <= 0)
            errors.Custom("areaSqm", true, "Area must be greater than zero.").Code("areaSqm", "property.area_not_positive");

        if (string.IsNullOrWhiteSpace(request.City))
            errors.Custom("city", true, "City is required.").Code("city", "property.city_required");
        if (string.IsNullOrWhiteSpace(request.District))
            errors.Custom("district", true, "District is required.").Code("district", "property.district_required");

        // Empty is allowed: every unit that predates the field has no category. A value that is not one of them is a
        // refusal that names the list, so a form can show the caller what it may send.
        if (!string.IsNullOrWhiteSpace(request.Category) && PropertyCategories.Normalize(request.Category) is null)
            errors.Custom("category", true, $"category must be one of {PropertyCategories.Joined}.")
                .Code("category", "property.category_not_allowed",
                    new Dictionary<string, object?> { ["allowed"] = PropertyCategories.Joined });

        return errors.Any ? errors.Problem() : null;
    }

    /// One place turns a stored unit into the record the public page and the editor both read, so a field added to
    /// the form cannot reach one and miss the other.
    private static PropertyDetailDto BuildDetail(Property property, Localizer loc, IStorageService storage)
    {
        var key = property.Id.ToString();
        var media = property.Media.OrderBy(m => m.SortOrder).Select(m => MediaMapper.ToDto(m, storage)).ToList();
        var features = property.Features.OrderBy(f => f.SortOrder)
            .Select(f => loc.T("property", key, $"feature:{f.Id}", f.Label)).ToArray();

        return new PropertyDetailDto(
            property.Id, property.Slug,
            loc.T("property", key, "title", property.Title),
            loc.T("property", key, "description", property.Description),
            property.Type.ToString().ToLowerInvariant(),
            property.Status.ToString().ToLowerInvariant(),
            property.Price, property.Currency, property.Bedrooms, property.Bathrooms, property.AreaSqm,
            property.ParkingSpaces, property.Floor, property.City, property.District, property.Address,
            property.Latitude, property.Longitude, property.IsPublished, property.IsFeatured,
            property.ProjectId,
            property.Project is null ? null : loc.T("project", property.Project.Id.ToString(), "name", property.Project.Name),
            property.Project?.Slug,
            property.AgentId, property.Agent?.FullName,
            features, media, property.CreatedAt, property.UpdatedAt, property.IsVip, property.Category);
    }

    private static PropertyAdminSummaryDto ToAdminSummary(Property p, Localizer loc, IStorageService storage)
    {
        var key = p.Id.ToString();
        var cover = p.Media.OrderByDescending(m => m.IsCover).ThenBy(m => m.SortOrder).FirstOrDefault();
        var excerpt = loc.T("property", key, "description", p.Description);
        return new PropertyAdminSummaryDto(
            p.Id, p.Slug,
            loc.T("property", key, "title", p.Title),
            string.IsNullOrWhiteSpace(excerpt) ? null : (excerpt.Length > 160 ? excerpt[..160].TrimEnd() + "..." : excerpt),
            p.Type.ToString().ToLowerInvariant(),
            p.Status.ToString().ToLowerInvariant(),
            p.Price, p.Currency, p.Bedrooms, p.Bathrooms, p.AreaSqm, p.City, p.District, p.IsFeatured,
            MediaAddress.Of(cover, storage),
            cover?.Lqip,
            p.Project is null ? null : loc.T("project", p.Project.Id.ToString(), "name", p.Project.Name),
            p.Media.Count,
            p.ProjectId,
            p.IsPublished,
            p.IsVip,
            p.Category);
    }

    private static PropertySummaryDto ToSummary(Property p, Localizer loc, IStorageService storage)
    {
        var key = p.Id.ToString();
        var cover = p.Media.OrderByDescending(m => m.IsCover).ThenBy(m => m.SortOrder).FirstOrDefault();
        var excerpt = loc.T("property", key, "description", p.Description);
        return new PropertySummaryDto(
            p.Id, p.Slug,
            loc.T("property", key, "title", p.Title),
            string.IsNullOrWhiteSpace(excerpt) ? null : (excerpt.Length > 160 ? excerpt[..160].TrimEnd() + "..." : excerpt),
            p.Type.ToString().ToLowerInvariant(),
            p.Status.ToString().ToLowerInvariant(),
            p.Price, p.Currency, p.Bedrooms, p.Bathrooms, p.AreaSqm, p.City, p.District, p.IsFeatured,
            MediaAddress.Of(cover, storage),
            cover?.Lqip,
            p.Project is null ? null : loc.T("project", p.Project.Id.ToString(), "name", p.Project.Name),
            p.Media.Count,
            p.Category);
    }

    private static Guid? Actor(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
}
