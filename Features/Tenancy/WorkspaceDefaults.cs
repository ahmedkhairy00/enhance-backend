using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;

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
    /// <summary>
    /// <paramref name="ownerId"/> and <paramref name="ownerName"/> are the person who will run the workspace. Given
    /// them, the workspace also gets its first team, because a workspace with nobody in a team is a workspace where
    /// the teams screen starts empty and every person has to be placed by hand before anything can be assigned.
    ///
    /// The team is named after the person who manages it, in the workspace's own language, and the name is written
    /// once: replacing the manager does not rename it. A team called "Omar's team" run by somebody else is worse than
    /// a plain name, so a later manager either renames it in the same action that moves it, or leaves the name to the
    /// admin who can see the teams screen.
    /// </summary>
    public static async Task ApplyAsync(AppDbContext db, Guid tenantId, string? companyName, Guid? ownerId = null,
        string? ownerName = null, CancellationToken ct = default)
    {
        var name = string.IsNullOrWhiteSpace(companyName) ? "Workspace" : companyName.Trim();

        var home = new SitePage { TenantId = tenantId, Slug = "home", Title = name };
        var offering = new SitePage { TenantId = tenantId, Slug = "offering", Title = "What we offer" };
        db.SitePages.AddRange(home, offering);

        var menu = new[]
        {
            new NavItem { TenantId = tenantId, Label = "Home", Url = "/", SortOrder = 1 },
            new NavItem { TenantId = tenantId, Label = "Properties", Url = "/properties", SortOrder = 2 },
            new NavItem { TenantId = tenantId, Label = "Projects", Url = "/projects", SortOrder = 3 },
            new NavItem { TenantId = tenantId, Label = "What we offer", Url = "/offering", SortOrder = 4 },
            new NavItem { TenantId = tenantId, Label = "Contact", Url = "/contact", SortOrder = 5 }
        };
        db.NavItems.AddRange(menu);

        /*
         * The menu and the second page are written in every language the product ships, not in English alone.
         * A workspace whose owner reads Arabic must not greet their visitors with an English menu, and the seed is
         * the only place these words exist: nobody typed them for this company.
         */
        var labels = new (NavItem Item, string Ar, string Es, string Fr, string De)[]
        {
            (menu[0], "الرئيسية", "Inicio", "Accueil", "Startseite"),
            (menu[1], "العقارات", "Propiedades", "Biens", "Immobilien"),
            (menu[2], "المشاريع", "Proyectos", "Projets", "Projekte"),
            (menu[3], "ما نقدمه", "Qué ofrecemos", "Ce que nous proposons", "Was wir bieten"),
            (menu[4], "اتصل بنا", "Contacto", "Contact", "Kontakt")
        };
        foreach (var (item, ar, es, fr, de) in labels)
        {
            db.Translations.AddRange(
                Translated(tenantId, "ar", "nav", item.Id, "label", ar),
                Translated(tenantId, "es", "nav", item.Id, "label", es),
                Translated(tenantId, "fr", "nav", item.Id, "label", fr),
                Translated(tenantId, "de", "nav", item.Id, "label", de));
        }
        db.Translations.AddRange(
            Translated(tenantId, "ar", "page", offering.Id, "title", "ما نقدمه"),
            Translated(tenantId, "es", "page", offering.Id, "title", "Qué ofrecemos"),
            Translated(tenantId, "fr", "page", offering.Id, "title", "Ce que nous proposons"),
            Translated(tenantId, "de", "page", offering.Id, "title", "Was wir bieten"));

        db.SiteSettings.AddRange(
            new SiteSetting { TenantId = tenantId, Key = "brand.name", Value = name, Group = "brand" },
            new SiteSetting { TenantId = tenantId, Key = "brand.legalName", Value = name, Group = "brand" });

        
        // The workspace's first team, managed by the person who owns it. Named after him, in the language the
        // workspace runs, because that is what people call it out loud.
        if (ownerId is { } managerId)
        {
            var language = await db.Languages.Where(l => l.IsDefault).Select(l => l.Code)
                .FirstOrDefaultAsync(ct) ?? "en";
            var person = string.IsNullOrWhiteSpace(ownerName) ? name : ownerName!.Trim();
            var teamName = language.StartsWith("ar", StringComparison.OrdinalIgnoreCase)
                ? $"فريق {person}"
                : $"{person}'s team";
            db.Teams.Add(new Team { TenantId = tenantId, Name = teamName, ManagerUserId = managerId });
        }

await db.SaveChangesAsync(ct);
    }

    private static Translation Translated(Guid tenantId, string language, string ns, Guid key, string field, string value) =>
        new()
        {
            TenantId = tenantId,
            LanguageCode = language,
            Namespace = ns,
            EntityKey = key.ToString(),
            Field = field,
            Value = value
        };
}
