using Enhance.Api.Common;
using Enhance.Api.Features.Permissions;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Content;

public sealed record SiteSettingDto(string Key, string Value, string Group);
public sealed record SiteSettingUpsert(string Key, string Value);
public sealed record SettingsUpdateRequest(IReadOnlyList<SiteSettingUpsert> Settings);
public sealed record NavAdminDto(Guid Id, string Label, string Url, int SortOrder, bool IsPublished);
public sealed record NavItemUpsert(string Label, string Url, int? SortOrder, bool? IsPublished);

/// <summary>
/// The parts of the site a workspace owner changes about their own business: the name and the contact details
/// the site prints, and the menu at the top of every page. Both were in the database from the start with no
/// way in from the back office, which left a change of phone number to a developer.
/// </summary>
public static class AdminContentEndpoints
{
    public static IEndpointRouteBuilder MapAdminContentEndpoints(this IEndpointRouteBuilder app)
    {
        // Both gates stand: the Manager policy is the role floor, and the component is what an admin can hand to
        // somebody below it. Sales is refused by the policy, and the component can be granted or withdrawn.
        var admin = app.MapGroup("/admin/content").WithTags("Admin: Content").RequireAuthorization("Manager")
            .RequireComponent(ComponentRegistry.AdminContent);

        admin.MapGet("/settings", async (AppDbContext db, CancellationToken ct) =>
        {
            var settings = await db.SiteSettings.AsNoTracking().OrderBy(s => s.Group).ThenBy(s => s.Key).ToListAsync(ct);
            return Results.Ok(settings.Select(s => new SiteSettingDto(s.Key, s.Value, s.Group)).ToList());
        })
        .WithName("GetSiteSettings");

        admin.MapPut("/settings", async (SettingsUpdateRequest request, AppDbContext db, CancellationToken ct) =>
        {
            var saved = 0;
            foreach (var item in request.Settings)
            {
                var key = item.Key?.Trim();
                if (string.IsNullOrWhiteSpace(key)) return ApiResults.BadRequest("Every setting needs a key.");
                var setting = await db.SiteSettings.FirstOrDefaultAsync(s => s.Key == key, ct);
                if (setting is null)
                {
                    setting = new SiteSetting { Key = key, Group = GroupFor(key) };
                    db.SiteSettings.Add(setting);
                }
                setting.Value = item.Value ?? string.Empty;
                saved++;
            }
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { saved });
        })
        .WithName("UpdateSiteSettings");

        admin.MapGet("/nav", async (AppDbContext db, CancellationToken ct) =>
        {
            var items = await db.NavItems.AsNoTracking().OrderBy(n => n.SortOrder).ToListAsync(ct);
            return Results.Ok(items.Select(n => new NavAdminDto(n.Id, n.Label, n.Url, n.SortOrder, n.IsPublished)).ToList());
        })
        .WithName("GetNavItems");

        admin.MapPost("/nav", async (NavItemUpsert request, AppDbContext db, CancellationToken ct) =>
        {
            var invalid = ValidateNav(request);
            if (invalid is not null) return invalid;
            var next = (await db.NavItems.Select(n => (int?)n.SortOrder).MaxAsync(ct) ?? 0) + 1;
            var item = new NavItem
            {
                Label = request.Label.Trim(),
                Url = request.Url.Trim(),
                SortOrder = request.SortOrder ?? next,
                IsPublished = request.IsPublished ?? true
            };
            db.NavItems.Add(item);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new NavAdminDto(item.Id, item.Label, item.Url, item.SortOrder, item.IsPublished));
        })
        .WithName("CreateNavItem");

        admin.MapPut("/nav/{id:guid}", async (Guid id, NavItemUpsert request, AppDbContext db, CancellationToken ct) =>
        {
            var invalid = ValidateNav(request);
            if (invalid is not null) return invalid;
            var item = await db.NavItems.FirstOrDefaultAsync(n => n.Id == id, ct);
            if (item is null) return ApiResults.NotFound("That menu link was not found.");
            item.Label = request.Label.Trim();
            item.Url = request.Url.Trim();
            item.SortOrder = request.SortOrder ?? item.SortOrder;
            item.IsPublished = request.IsPublished ?? item.IsPublished;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new NavAdminDto(item.Id, item.Label, item.Url, item.SortOrder, item.IsPublished));
        })
        .WithName("UpdateNavItem");

        admin.MapDelete("/nav/{id:guid}", async (Guid id, AppDbContext db, CancellationToken ct) =>
        {
            var item = await db.NavItems.FirstOrDefaultAsync(n => n.Id == id, ct);
            if (item is null) return ApiResults.NotFound("That menu link was not found.");
            db.NavItems.Remove(item);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        })
        .WithName("DeleteNavItem");

        return app;
    }

    private static IResult? ValidateNav(NavItemUpsert request)
    {
        if (string.IsNullOrWhiteSpace(request.Label)) return ApiResults.BadRequest("A menu link needs a label.");
        var url = request.Url?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(url)) return ApiResults.BadRequest("A menu link needs an address.");
        // A link is either a path inside this site or a full address elsewhere; anything else is a typo.
        if (!url.StartsWith('/') && !url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return ApiResults.BadRequest("Use a path starting with / or a full http(s) address.");
        return null;
    }

    /** Groups only decide how the settings screen is laid out, so a new key lands next to its neighbours. */
    private static string GroupFor(string key) => key.StartsWith("brand.", StringComparison.OrdinalIgnoreCase) ? "brand"
        : key.StartsWith("contact.", StringComparison.OrdinalIgnoreCase) ? "contact"
        : key.StartsWith("hero.", StringComparison.OrdinalIgnoreCase) ? "hero"
        : "general";
}
