using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Infrastructure.Configuration;
using Enhance.Api.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Tenancy;

/// <summary>
/// The pass that puts the platform's own front page into a database, so a workspace never comes up without the page
/// the product's front door is built from.
///
/// It runs on every start, for the platform's own workspace only, and it does not sit behind a seed switch: the page is
/// part of the product, not demonstration content, and a deployment that switches seeding off is exactly the one that
/// would otherwise serve a front door with nothing behind it. A fresh database gets the page with every block the copy
/// table names, the moment a start finds the workspace <c>Tenancy:DefaultSlug</c> points at.
///
/// It creates the page when it is absent and does nothing else. Not one field, not one translation, not one block of a
/// page that already exists: a page that exists may have words the owner wrote and blocks the owner removed, and a pass
/// that "refreshes" it is a pass that one day overwrites a sentence somebody chose or puts back a block they threw away.
/// A block added to the product after a page exists is added from the console, where the owner can see it happen.
///
/// The words it writes when it does create the page come from <see cref="PlatformCopy"/>, the same table the seeder
/// uses. It is idempotent: the second start finds the page and writes nothing.
/// </summary>
public static class PlatformPageEnsure
{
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
            // Left exactly as it is, blocks included: what is on the page is the owner's decision, made in the console.
            logger.LogInformation(
                "The platform page is already in {Slug}: nothing written, and its words and blocks are left as they are.",
                platform.Slug);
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
}
