using Enhance.Api.Data;
using Enhance.Api.Domain;

namespace Enhance.Api.Features.Tenancy;

/// <summary>
/// What a workspace needs before anyone can edit it: a page to hold the hero, the second page the menu points
/// at, the menu itself, and its own brand identity.
///
/// Content is deliberately not seeded. A new workspace starts on the site's own defaults with the company's
/// name, never with another company's words, photographs or claims: the seeded owner's workspace is the only
/// one that carries written copy, and it carries it because someone wrote it for that company.
///
/// Every row is written with the tenant it belongs to, because the caller may be an admin creating another
/// workspace from inside their own (the bulk route), where the request's own tenant is not this one.
/// </summary>
public static class WorkspaceDefaults
{
    public static async Task ApplyAsync(AppDbContext db, Guid tenantId, string? companyName, CancellationToken ct = default)
    {
        var name = string.IsNullOrWhiteSpace(companyName) ? "Workspace" : companyName.Trim();

        db.SitePages.AddRange(
            new SitePage { TenantId = tenantId, Slug = "home", Title = name },
            new SitePage { TenantId = tenantId, Slug = "offering", Title = "What we offer" });

        db.NavItems.AddRange(
            new NavItem { TenantId = tenantId, Label = "Home", Url = "/", SortOrder = 1 },
            new NavItem { TenantId = tenantId, Label = "Properties", Url = "/properties", SortOrder = 2 },
            new NavItem { TenantId = tenantId, Label = "Projects", Url = "/projects", SortOrder = 3 },
            new NavItem { TenantId = tenantId, Label = "What we offer", Url = "/offering", SortOrder = 4 },
            new NavItem { TenantId = tenantId, Label = "Contact", Url = "/contact", SortOrder = 5 });

        db.SiteSettings.AddRange(
            new SiteSetting { TenantId = tenantId, Key = "brand.name", Value = name, Group = "brand" },
            new SiteSetting { TenantId = tenantId, Key = "brand.legalName", Value = name, Group = "brand" });

        await db.SaveChangesAsync(ct);
    }
}
