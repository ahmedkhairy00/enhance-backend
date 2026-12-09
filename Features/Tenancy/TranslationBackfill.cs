using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Tenancy;

/// <summary>
/// The one-off pass that gives the workspaces created before the seed learned the other languages the menu and
/// the second page the seed wrote for them. It fills only what is missing, and it never overwrites:
///
/// <list type="bullet">
/// <item>a translation row that already exists for that language, whatever it says, is left exactly as it is;</item>
/// <item>a menu entry or page whose text no longer matches the seed's own default is left alone entirely, because
/// the owner has written their own words and a translation of our old default would label their page wrongly.</item>
/// </list>
///
/// It reports what it would touch before it touches anything: <c>Seed:BackfillTranslations</c> set to
/// <c>report</c> counts the rows and writes nothing, and <c>true</c> writes them. Running it twice adds nothing
/// the second time.
/// </summary>
public static class TranslationBackfill
{
    /// <summary>The switch this pass lives behind. Read in <see cref="SeedPipeline"/>.</summary>
    public const string ConfigKey = "Seed:BackfillTranslations";

    private static readonly (string Url, string Label, string Ar, string Es, string Fr, string De)[] Menu =
    {
        ("/", "Home", "الرئيسية", "Inicio", "Accueil", "Startseite"),
        ("/properties", "Properties", "العقارات", "Propiedades", "Biens", "Immobilien"),
        ("/projects", "Projects", "المشاريع", "Proyectos", "Projets", "Projekte"),
        ("/offering", "What we offer", "ما نقدمه", "Qué ofrecemos", "Ce que nous proposons", "Was wir bieten"),
        ("/contact", "Contact", "اتصل بنا", "Contacto", "Contact", "Kontakt")
    };

    private static readonly (string Language, string Title)[] OfferingPage =
    {
        ("ar", "ما نقدمه"),
        ("es", "Qué ofrecemos"),
        ("fr", "Ce que nous proposons"),
        ("de", "Was wir bieten")
    };

    private static readonly string[] Languages = { "ar", "es", "fr", "de" };

    private sealed record Report(int Tenants, int WouldAdd, int AlreadyThere, int LeftAlone, List<string> Lines);

    public static async Task RunAsync(AppDbContext db, bool apply, ILogger logger, CancellationToken ct = default)
    {
        var report = await BuildAsync(db, ct);

        foreach (var line in report.Lines) logger.LogInformation("{Line}", line);

        var verb = apply ? "wrote" : "would write";
        logger.LogInformation(
            "Translation backfill ({Mode}): {Tenants} workspaces scanned, {Added} rows {Verb} (ar/es/fr/de), {Already} already translated, {Left} left alone because the workspace wrote its own text.",
            apply ? "apply" : "report", report.Tenants, report.WouldAdd, verb, report.AlreadyThere, report.LeftAlone);
    }

    private static async Task<Report> BuildAsync(AppDbContext db, CancellationToken ct)
    {
        var tenants = await db.Tenants.AsNoTracking().OrderBy(t => t.Slug).ToListAsync(ct);
        var navItems = await db.NavItems.IgnoreQueryFilters().AsNoTracking().ToListAsync(ct);
        var pages = await db.SitePages.IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.Slug == "offering").ToListAsync(ct);
        var existing = await db.Translations.IgnoreQueryFilters().AsNoTracking()
            .Select(t => new { t.TenantId, t.LanguageCode, t.Namespace, t.EntityKey, t.Field })
            .ToListAsync(ct);

        var have = existing.Select(t => (t.TenantId, t.LanguageCode, t.Namespace, t.EntityKey, t.Field)).ToHashSet();

        var toAdd = new List<Translation>();
        var lines = new List<string>();
        var already = 0;
        var leftAlone = 0;

        foreach (var tenant in tenants)
        {
            var own = navItems.Where(n => n.TenantId == tenant.Id).ToList();
            var page = pages.FirstOrDefault(p => p.TenantId == tenant.Id);
            var addedHere = 0;
            var keptHere = 0;

            foreach (var entry in Menu)
            {
                var item = own.FirstOrDefault(n => n.Url == entry.Url);
                if (item is null) continue;

                // Their words, not ours: a label the owner rewrote is not a translation of our default any more.
                if (!string.Equals(item.Label?.Trim(), entry.Label, StringComparison.Ordinal)) { leftAlone++; continue; }

                foreach (var language in Languages)
                {
                    if (have.Contains((tenant.Id, language, "nav", item.Id.ToString(), "label"))) { already++; continue; }
                    var value = language switch { "ar" => entry.Ar, "es" => entry.Es, "fr" => entry.Fr, _ => entry.De };
                    toAdd.Add(new Translation
                    {
                        TenantId = tenant.Id, LanguageCode = language, Namespace = "nav",
                        EntityKey = item.Id.ToString(), Field = "label", Value = value
                    });
                    addedHere++;
                }
            }

            if (page is not null)
            {
                if (!string.Equals(page.Title?.Trim(), "What we offer", StringComparison.Ordinal)) { leftAlone++; }
                else
                {
                    foreach (var (language, title) in OfferingPage)
                    {
                        if (have.Contains((tenant.Id, language, "page", page.Id.ToString(), "title"))) { already++; continue; }
                        toAdd.Add(new Translation
                        {
                            TenantId = tenant.Id, LanguageCode = language, Namespace = "page",
                            EntityKey = page.Id.ToString(), Field = "title", Value = title
                        });
                        addedHere++;
                    }
                }
            }

            keptHere = own.Count;
            if (addedHere > 0 || keptHere > 0)
                lines.Add($"  {tenant.Slug}: {addedHere} rows to add, {keptHere} menu entries in the workspace");
        }

        return new Report(tenants.Count, toAdd.Count, already, leftAlone, lines);
    }

    /// <summary>Writes the rows the report counted. Separate so the report can be read before anything changes.</summary>
    public static async Task<int> ApplyAsync(AppDbContext db, ILogger logger, CancellationToken ct = default)
    {
        var report = await BuildAsync(db, ct);
        if (report.WouldAdd == 0)
        {
            logger.LogInformation("Translation backfill: nothing to add.");
            return 0;
        }

        var tenants = await db.Tenants.AsNoTracking().ToListAsync(ct);
        var navItems = await db.NavItems.IgnoreQueryFilters().AsNoTracking().ToListAsync(ct);
        var pages = await db.SitePages.IgnoreQueryFilters().AsNoTracking().Where(p => p.Slug == "offering").ToListAsync(ct);
        var existing = await db.Translations.IgnoreQueryFilters().AsNoTracking()
            .Select(t => new { t.TenantId, t.LanguageCode, t.Namespace, t.EntityKey, t.Field })
            .ToListAsync(ct);
        var have = existing.Select(t => (t.TenantId, t.LanguageCode, t.Namespace, t.EntityKey, t.Field)).ToHashSet();

        var rows = new List<Translation>();
        foreach (var tenant in tenants)
        {
            var own = navItems.Where(n => n.TenantId == tenant.Id).ToList();
            foreach (var entry in Menu)
            {
                var item = own.FirstOrDefault(n => n.Url == entry.Url);
                if (item is null || !string.Equals(item.Label?.Trim(), entry.Label, StringComparison.Ordinal)) continue;
                foreach (var language in Languages)
                {
                    if (have.Contains((tenant.Id, language, "nav", item.Id.ToString(), "label"))) continue;
                    var value = language switch { "ar" => entry.Ar, "es" => entry.Es, "fr" => entry.Fr, _ => entry.De };
                    rows.Add(new Translation
                    {
                        TenantId = tenant.Id, LanguageCode = language, Namespace = "nav",
                        EntityKey = item.Id.ToString(), Field = "label", Value = value
                    });
                }
            }

            var page = pages.FirstOrDefault(p => p.TenantId == tenant.Id);
            if (page is null || !string.Equals(page.Title?.Trim(), "What we offer", StringComparison.Ordinal)) continue;
            foreach (var (language, title) in OfferingPage)
            {
                if (have.Contains((tenant.Id, language, "page", page.Id.ToString(), "title"))) continue;
                rows.Add(new Translation
                {
                    TenantId = tenant.Id, LanguageCode = language, Namespace = "page",
                    EntityKey = page.Id.ToString(), Field = "title", Value = title
                });
            }
        }

        if (rows.Count == 0) return 0;
        db.Translations.AddRange(rows);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Translation backfill: wrote {Count} rows.", rows.Count);
        return rows.Count;
    }
}
