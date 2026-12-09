using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Tenancy;

/// <summary>
/// The one-off pass that puts the revised landing and offering copy into a database that was built before the copy
/// was revised. It reads the words from <see cref="LandingCopy"/>, which is the same table the seeder writes, so the
/// two can never disagree about what the page is meant to say.
///
/// It rewrites a field only when the field still holds the words the seeder wrote. Anything the owner has typed is
/// left exactly as it is, in the default language and in every translation beside it: a sentence somebody wrote for
/// their own company is not ours to replace. Running it twice changes nothing the second time, because after the
/// first run no field matches the old text any more.
///
/// The switch is <c>Seed:LandingCopy</c>. It is on unless it is set to <c>false</c>, because the page it rewrites is
/// the platform's own, and the words being replaced promise things the product does not do.
/// </summary>
public static class LandingCopyRevision
{
    public const string ConfigKey = "Seed:LandingCopy";

    private sealed record Report(int Pages, int Fields, int Items, int Already, int LeftAlone, List<string> Lines);

    public static async Task RunAsync(AppDbContext db, ILogger logger, CancellationToken ct = default)
    {
        var report = await BuildAsync(db, ct);

        foreach (var line in report.Lines) logger.LogInformation("{Line}", line);

        logger.LogInformation(
            "Landing copy revision: {Pages} pages read, {Fields} page and section fields rewritten, {Items} items rewritten, {Already} already current, {Left} left alone because the workspace wrote its own text.",
            report.Pages, report.Fields, report.Items, report.Already, report.LeftAlone);

        if (report.Fields + report.Items > 0)
        {
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Landing copy revision written.");
        }
    }

    private static async Task<Report> BuildAsync(AppDbContext db, CancellationToken ct)
    {
        var slugs = new[] { "home", "offering" };
        var pages = await db.SitePages
            .Include(p => p.Sections)
            .ThenInclude(s => s.Items)
            .Where(p => slugs.Contains(p.Slug))
            .ToListAsync(ct);

        var keys = pages
            .SelectMany(p => p.Sections.Select(s => s.Id.ToString())
                .Concat(p.Sections.SelectMany(s => s.Items.Select(i => i.Id.ToString()))))
            .Concat(pages.Select(p => p.Id.ToString()))
            .ToList();

        var translations = await db.Translations
            .Where(t => keys.Contains(t.EntityKey))
            .ToListAsync(ct);

        var fields = 0;
        var items = 0;
        var already = 0;
        var leftAlone = 0;

        // A field is either still the seed's own text (rewrite it), already the revised text (nothing to do), or
        // somebody's own words (leave it, and say so).
        bool Current(string? stored, string en) => string.Equals(stored?.Trim(), en.Trim(), StringComparison.Ordinal);
        var lines = new List<string>();

        void SetTranslation(Guid tenantId, string ns, Guid key, string field, string language, string value, bool onlyWhenMissing)
        {
            if (onlyWhenMissing && translations.Any(t => t.Namespace == ns && t.EntityKey == key.ToString()
                && t.Field == field && t.LanguageCode == language))
            {
                return;
            }

            var row = translations.FirstOrDefault(t => t.Namespace == ns && t.EntityKey == key.ToString()
                && t.Field == field && t.LanguageCode == language);
            if (row is null)
            {
                db.Translations.Add(new Translation
                {
                    TenantId = tenantId,
                    LanguageCode = language,
                    Namespace = ns,
                    EntityKey = key.ToString(),
                    Field = field,
                    Value = value
                });
                return;
            }

            row.Value = value;
        }

        foreach (var page in pages)
        {
            // The landing hero's second button: settings the seed never wrote, so nothing of the owner's to keep.
            var hero = page.Sections.FirstOrDefault(s => s.Key == "hero");
            if (page.Slug == "home" && hero is not null && !(hero.DataJson ?? "").Contains("secondaryLabel", StringComparison.Ordinal))
            {
                hero.DataJson = LandingCopy.HeroSecondaryJson();
                foreach (var (language, label) in LandingCopy.HeroSecondary.Where(h => h.Language != "en"))
                    SetTranslation(page.TenantId, "section", hero.Id, "secondaryLabel", language, label, true);
                already++;
            }

            foreach (var line in LandingCopy.Lines.Where(l => l.Page == page.Slug))
            {
                // A line whose English is unchanged only gains the languages it never had. It is not rewritten, so a
                // second start finds nothing missing and writes nothing.
                var translateOnly = string.Equals(line.En, line.Old, StringComparison.Ordinal);

                if (line.Section.Length == 0)
                {
                    if (translateOnly)
                    {
                        foreach (var language in LandingCopy.Languages)
                            SetTranslation(page.TenantId, "page", page.Id, line.Field, language,
                                LandingCopy.In(language, line.En, line.Ar, line.Es, line.Fr, line.De), true);
                        continue;
                    }
                    if (!Matches(LandingCopy.Read(page, line.Field), line.Old))
                    {
                        if (Current(LandingCopy.Read(page, line.Field), line.En)) already++;
                        else if (!string.IsNullOrWhiteSpace(LandingCopy.Read(page, line.Field))) leftAlone++;
                        continue;
                    }

                    Apply(page, line.Field, line.En);
                    foreach (var language in LandingCopy.Languages)
                        SetTranslation(page.TenantId, "page", page.Id, line.Field, language,
                            LandingCopy.In(language, line.En, line.Ar, line.Es, line.Fr, line.De), false);
                    fields++;
                    continue;
                }

                var section = page.Sections.FirstOrDefault(s => s.Key == line.Section);
                if (section is null) continue;
                if (translateOnly)
                {
                    foreach (var language in LandingCopy.Languages)
                        SetTranslation(page.TenantId, "section", section.Id, line.Field, language,
                            LandingCopy.In(language, line.En, line.Ar, line.Es, line.Fr, line.De), true);
                    continue;
                }
                // An older seed wrote the two paragraphs on the offering page into the subtitle column, which that
                // page does not render, so nobody ever saw them. Read the paragraph from where it actually is, and
                // clear the column it was left in.
                var stored = LandingCopy.Read(section, line.Field);
                if (line.Field == "body" && !Matches(stored, line.Old) && Matches(section.Subtitle, line.Old))
                {
                    stored = section.Subtitle;
                    section.Subtitle = null;
                }

                if (!Matches(stored, line.Old))
                {
                    if (Current(stored, line.En)) already++;
                    else if (!string.IsNullOrWhiteSpace(stored)) leftAlone++;
                    continue;
                }

                Apply(section, line.Field, line.En);
                foreach (var language in LandingCopy.Languages)
                    SetTranslation(page.TenantId, "section", section.Id, line.Field, language,
                        LandingCopy.In(language, line.En, line.Ar, line.Es, line.Fr, line.De), false);
                fields++;
            }

            foreach (var line in LandingCopy.Items.Where(i => i.Page == page.Slug))
            {
                var section = page.Sections.FirstOrDefault(s => s.Key == line.Section);
                if (section is null) continue;
                var row = section.Items.OrderBy(i => i.SortOrder).ElementAtOrDefault(line.Index);
                if (row is null) continue;
                if (string.Equals(line.En, line.Old, StringComparison.Ordinal))
                {
                    foreach (var language in LandingCopy.Languages)
                        SetTranslation(page.TenantId, "sectionItem", row.Id, line.Field, language,
                            LandingCopy.In(language, line.En, line.Ar, line.Es, line.Fr, line.De), true);
                    continue;
                }
                if (!Matches(LandingCopy.Read(row, line.Field), line.Old))
                {
                    if (Current(LandingCopy.Read(row, line.Field), line.En)) already++;
                    else if (!string.IsNullOrWhiteSpace(LandingCopy.Read(row, line.Field))) leftAlone++;
                    continue;
                }

                Apply(row, line.Field, line.En);
                foreach (var language in LandingCopy.Languages)
                    SetTranslation(page.TenantId, "sectionItem", row.Id, line.Field, language,
                        LandingCopy.In(language, line.En, line.Ar, line.Es, line.Fr, line.De), false);
                items++;
            }

            lines.Add($"{page.Slug}: {page.Sections.Count} sections read");
        }

        return new Report(pages.Count, fields, items, already, leftAlone, lines);
    }

    /// <summary>True when the stored text is the seed's own, ignoring the whitespace a previous pass may have added.</summary>
    private static bool Matches(string? stored, string expected) =>
        string.Equals(stored?.Trim(), expected.Trim(), StringComparison.Ordinal);

    private static void Apply(SitePage page, string field, string value)
    {
        switch (field)
        {
            case "title": page.Title = value; break;
            case "metaDescription": page.MetaDescription = value; break;
        }
    }

    private static void Apply(SiteSection section, string field, string value)
    {
        switch (field)
        {
            case "eyebrow": section.Eyebrow = value; break;
            case "title": section.Title = value; break;
            case "subtitle": section.Subtitle = value; break;
            case "body": section.Body = value; break;
            case "actionLabel": section.ActionLabel = value; break;
            case "actionUrl": section.ActionUrl = value; break;
        }
    }

    private static void Apply(SectionItem item, string field, string value)
    {
        switch (field)
        {
            case "title": item.Title = value; break;
            case "body": item.Body = value; break;
            case "label": item.Label = value; break;
            case "value": item.Value = value; break;
        }
    }
}
