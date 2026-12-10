using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Infrastructure.Configuration;
using Enhance.Api.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Tenancy;

/// <summary>
/// The pass that puts the platform's own front page into a database that was built before the page existed.
///
/// The seeder writes the page, but it returns early once the workspace has site settings, so every deployment that
/// was seeded before this page was written would never have it: /api/content/pages/platform answered 404 there while
/// it answered with the page on a fresh database. This runs on every start for the platform's own workspace only and
/// creates the page when it is absent.
///
/// It never edits a page that is already there. Not one field, not one translation: a page that exists may have words
/// the owner wrote, and a pass that "refreshes" copy is a pass that one day overwrites a sentence somebody chose. The
/// words it writes when it does create the page come from <see cref="PlatformCopy"/>, the same table the seeder uses.
///
/// The one thing it does to a page that exists is add a block that the page is missing, empty and switched off, in the
/// reading order the copy table gives it. A database seeded before a block existed would otherwise never get it: the
/// console edits the blocks that are there and never creates one, so the block could not appear at all. It adds only
/// what is absent, shifts nothing else out of the order the owner set, and never touches a block that is already there.
///
/// The switch is <c>Seed:PlatformPage</c>, on unless it is set to <c>false</c>. It is idempotent: the second start
/// finds the page and writes nothing.
/// </summary>
public static class PlatformPageEnsure
{
    public const string ConfigKey = "Seed:PlatformPage";

    /// <summary>True when this run created the page, false when it was already there or there is no workspace yet.</summary>
    public static async Task<bool> RunAsync(AppDbContext db, ITenantContext tenant, IConfiguration config, ILogger logger,
        CancellationToken ct = default)
    {
        // Every message below that means "the page is not there" is a Warning, not an Information. A deployment logs
        // at Warning, and a page that was never written looks exactly like a healthy start from the outside: the
        // route answers 404 and the log says nothing. The slug is the one value that decides it, so it is named every
        // time, together with the slugs that do exist, which is what tells an operator the two disagree.
        var slug = Settings.Read(config, "Tenancy:DefaultSlug");
        if (string.IsNullOrWhiteSpace(slug))
        {
            logger.LogWarning("The platform page was not written: Tenancy:DefaultSlug is not set, so there is no way to tell which workspace is the platform's own. Nothing was written.");
            return false;
        }

        var platform = await db.Tenants.AsNoTracking()
            .FirstOrDefaultAsync(t => t.Slug == slug && t.IsActive, ct);
        if (platform is null)
        {
            var active = await db.Tenants.AsNoTracking().Where(t => t.IsActive)
                .Select(t => t.Slug).OrderBy(s => s).ToListAsync(ct);
            logger.LogWarning(
                "The platform page was not written: no active workspace has the slug {Slug} that Tenancy:DefaultSlug names. The active slugs are {Slugs}. Nothing was written, and the page answers 404 until the two agree.",
                slug, active.Count == 0 ? "(none)" : string.Join(", ", active));
            return false;
        }

        // The workspace is the platform's own, so every read and every write below is bound to it and the page can
        // never land in a customer's workspace.
        tenant.Set(platform);

        var existing = await db.SitePages
            .Include(p => p.Sections)
            .FirstOrDefaultAsync(p => p.Slug == PlatformCopy.PageSlug, ct);
        if (existing is not null)
        {
            var added = await TopUpAsync(db, existing, platform.Slug, logger, ct);
            if (added == 0)
                logger.LogInformation("The platform page is already in {Slug}: nothing written, and its words are left as they are.", platform.Slug);
            return false;
        }

        var translations = new List<Translation>();
        void Tr(string lang, string ns, string key, string field, string value) =>
            translations.Add(new Translation { LanguageCode = lang, Namespace = ns, EntityKey = key, Field = field, Value = value });

        var page = PlatformCopy.BuildPage(Tr);
        db.SitePages.Add(page);
        db.Translations.AddRange(translations);
        await db.SaveChangesAsync(ct);

        // Warning rather than Information: this is the only record of which workspace received the page, and a page
        // written into a workspace whose slug the public address does not resolve to is invisible from outside. The
        // slug is named so that mismatch can be seen in a production log instead of being found by opening the site.
        logger.LogWarning("Created the platform page in the workspace {Slug}: {Sections} sections and {Translations} translations from the copy table. The public site serves this page only where its host label or X-Tenant header resolves to that same slug, so Tenancy:DefaultSlug and the address have to agree.",
            platform.Slug, page.Sections.Count, translations.Count);
        return true;
    }

    /// <summary>
    /// Adds the blocks a page is missing, empty and switched off, and nothing else. Returns how many it added.
    /// A missing block is placed before the first block that reads after it in the copy table, so the page keeps the
    /// order the owner set for the blocks that were already there.
    /// </summary>
    private static async Task<int> TopUpAsync(AppDbContext db, SitePage page, string slug, ILogger logger,
        CancellationToken ct)
    {
        var canonical = PlatformCopy.BuildPage((_, _, _, _, _) => { }).Sections.OrderBy(s => s.SortOrder).ToList();
        var order = canonical.Select(s => s.Key).ToList();
        var present = page.Sections.Select(s => s.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = canonical.Where(s => !present.Contains(s.Key)).ToList();
        if (missing.Count == 0) return 0;

        foreach (var section in missing)
        {
            var at = order.IndexOf(section.Key);
            var before = page.Sections
                .Where(s => order.IndexOf(s.Key) > at)
                .OrderBy(s => s.SortOrder)
                .FirstOrDefault();
            var sortOrder = before?.SortOrder ?? (page.Sections.Count == 0 ? 0 : page.Sections.Max(s => s.SortOrder) + 1);
            foreach (var later in page.Sections.Where(s => s.SortOrder >= sortOrder).ToList())
                later.SortOrder += 1;

            var row = new SiteSection
            {
                TenantId = page.TenantId,
                PageId = page.Id,
                Key = section.Key,
                Kind = section.Kind,
                SortOrder = sortOrder,
                // Off, and empty: the console is where its words and its picture are put in, and a block that says
                // nothing should not be on the page until somebody fills it and switches it on.
                IsPublished = false
            };
            page.Sections.Add(row);
            db.SiteSections.Add(row);
        }

        await db.SaveChangesAsync(ct);
        logger.LogWarning(
            "The platform page in {Slug} was missing {Count} block(s), so they were added empty and switched off: {Blocks}. Nothing that was already on the page was edited.",
            slug, missing.Count, string.Join(", ", missing.Select(s => s.Key)));
        return missing.Count;
    }
}
