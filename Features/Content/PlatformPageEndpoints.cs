using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Features.Permissions;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Content;

/// <summary>
/// The platform's own page, whole: every block on it, in every language it runs, in the order it renders.
///
/// This is the one writer for the page. The slider used to have a write of its own; it does not any more, because a
/// block with two writers ends up showing whichever one saved last. The slider screen saves through here like every
/// other block, and the page's public read is what the front renders, so the console and the page cannot disagree.
///
/// The set of blocks is the seeder's: this write edits the blocks that exist and never creates or removes one, so a
/// saved page cannot lose a block the front expects or gain one nobody designed. Items inside a block are the
/// operator's: they are added, removed and reordered here, and a removed item takes its translations with it.
/// </summary>
public static class PlatformPageEndpoints
{
    /// <summary>The slug of the platform's own page, the one <see cref="PlatformCopy"/> seeds.</summary>
    public const string PageSlug = "platform";

    private const string SectionNamespace = "section";
    private const string ItemNamespace = "sectionItem";

    /// <summary>The fields a block carries. Anything else in a translation map is refused rather than stored unseen.</summary>
    private static readonly string[] SectionFields = { "eyebrow", "title", "subtitle", "body", "actionLabel", "actionUrl" };

    /// <summary>The fields one item of a block carries.</summary>
    private static readonly string[] ItemFields = { "title", "body", "label", "value" };

    private static readonly Dictionary<string, SectionKind> Kinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["hero"] = SectionKind.Hero,
        ["featured-properties"] = SectionKind.FeaturedProperties,
        ["categories"] = SectionKind.Categories,
        ["offering"] = SectionKind.Offering,
        ["stats"] = SectionKind.Stats,
        ["testimonials"] = SectionKind.Testimonials,
        ["cta"] = SectionKind.Cta,
        ["contact"] = SectionKind.Contact,
        ["projects"] = SectionKind.Projects,
        ["richtext"] = SectionKind.RichText,
        ["gallery"] = SectionKind.Gallery,
        ["team"] = SectionKind.Team
    };

    public static IEndpointRouteBuilder MapPlatformPageEndpoints(this IEndpointRouteBuilder app)
    {
        // What the front renders: the blocks that are on, in order, in the language asked for. A field with no
        // translation in that language falls back to the page's own words rather than going blank, which is the
        // promise the console makes when it says "leave it empty and this language shows the text".
        app.MapGet("/content/platform/page", async (AppDbContext db, LanguageCatalog languages, HttpContext http,
            CancellationToken ct, string? lang = null) =>
        {
            var (language, _) = await languages.ResolveAsync(lang, http.Request.Headers.AcceptLanguage, ct);
            var defaultLanguage = await languages.DefaultCodeAsync(ct);

            var page = await LoadPageAsync(db, ct);
            if (page is null) return Results.Ok(PublicPage(null, Array.Empty<SiteSection>(), language, defaultLanguage));

            var visible = page.Sections.Where(s => s.IsPublished).OrderBy(s => s.SortOrder).ToList();
            var rows = await TranslationRowsAsync(db, visible, ct);
            return Results.Ok(PublicPage(page, visible, language, defaultLanguage, rows));
        })
        .WithName("GetPlatformPage")
        .AllowAnonymous();

        // The console's read: every block including the ones that are off, with every language it carries, so the
        // editor shows what a translator has not written yet instead of an empty field that looks saved.
        app.MapGet("/platform/page", async (AppDbContext db, LanguageCatalog languages, CancellationToken ct) =>
        {
            var active = (await languages.ActiveAsync(ct)).Select(l => l.Code).ToList();
            var defaultLanguage = await languages.DefaultCodeAsync(ct);

            var page = await LoadPageAsync(db, ct);
            if (page is null)
                return ApiResults.Conflict(
                    $"This workspace has no '{PageSlug}' page yet. The page is written when the workspace is built or on the next start.");

            var sections = page.Sections.OrderBy(s => s.SortOrder).ToList();
            var rows = await TranslationRowsAsync(db, sections, ct);

            return Results.Ok(new PlatformPageAdminDto(
                PageSlug,
                page.UpdatedAt,
                sections.Select(s => AdminSection(s, rows, active, defaultLanguage)).ToList(),
                active,
                defaultLanguage));
        })
        .WithName("GetPlatformPageAdmin")
        .RequireAuthorization()
        .RequireComponent(ComponentRegistry.PlatformContent);

        app.MapPut("/platform/page", async (PlatformPageRequest request, AppDbContext db, LanguageCatalog languages,
            CancellationToken ct) =>
        {
            var page = await LoadPageAsync(db, ct);
            if (page is null)
                return ApiResults.Conflict(
                    $"This workspace has no '{PageSlug}' page yet, so there is nothing to save onto. The page is written when the workspace is built or on the next start.");

            var active = (await languages.ActiveAsync(ct)).Select(l => l.Code).ToList();
            var activeSet = active.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var defaultLanguage = await languages.DefaultCodeAsync(ct);

            var incoming = request.Sections ?? Array.Empty<PlatformPageSectionInput>();
            if (incoming.Count == 0)
                return ApiResults.BadRequest("sections is required: send every block on the page, in the order it renders.");

            var sections = page.Sections.ToList();
            var byId = sections.ToDictionary(s => s.Id);
            var seen = new HashSet<Guid>();

            // Everything is checked before anything is written, so a bad field is refused as a whole request rather
            // than half applied: the page is one document and a half-saved document is worse than the old one.
            for (var i = 0; i < incoming.Count; i++)
            {
                var section = incoming[i];
                var at = $"sections[{i}]";

                if (section.Id is null || !byId.TryGetValue(section.Id.Value, out var existing))
                    return ApiResults.BadRequest($"{at}.id is not a block on this page.");
                if (!seen.Add(existing.Id))
                    return ApiResults.BadRequest($"{at}.id appears twice.");
                if (!string.IsNullOrWhiteSpace(section.Key)
                    && !string.Equals(section.Key.Trim(), existing.Key, StringComparison.Ordinal))
                    return ApiResults.BadRequest($"{at}.key is read-only: this block is '{existing.Key}'.");
                if (!string.IsNullOrWhiteSpace(section.Kind)
                    && !Kinds.TryGetValue(section.Kind.Trim(), out var kind))
                    return ApiResults.BadRequest(
                        $"{at}.kind '{section.Kind}' is not one of {string.Join(", ", Kinds.Keys)}.");
                else if (!string.IsNullOrWhiteSpace(section.Kind)) kind = Kinds[section.Kind.Trim()];

                var mediaError = MediaError(section.Media, $"{at}.media");
                if (mediaError is not null) return ApiResults.BadRequest(mediaError);

                var sectionTextError = TextError(section.Translations, SectionFields, activeSet, $"{at}.translations");
                if (sectionTextError is not null) return ApiResults.BadRequest(sectionTextError);

                var items = section.Items ?? Array.Empty<PlatformPageItemInput>();
                var itemIds = existing.Items.Select(item => item.Id).ToHashSet();
                var seenItems = new HashSet<Guid>();
                for (var j = 0; j < items.Count; j++)
                {
                    var item = items[j];
                    var itemAt = $"{at}.items[{j}]";
                    if (item.Id is not null && (!itemIds.Contains(item.Id.Value) || !seenItems.Add(item.Id.Value)))
                        return ApiResults.BadRequest($"{itemAt}.id is not an item of this block, or appears twice.");

                    var itemMediaError = MediaError(item.Media, $"{itemAt}.media");
                    if (itemMediaError is not null) return ApiResults.BadRequest(itemMediaError);
                    if (!string.IsNullOrWhiteSpace(item.Url) && !IsLink(item.Url))
                        return ApiResults.BadRequest($"{itemAt}.url must be a path, an anchor or an http(s) link.");

                    var itemTextError = TextError(item.Translations, ItemFields, activeSet, $"{itemAt}.translations");
                    if (itemTextError is not null) return ApiResults.BadRequest(itemTextError);
                }
            }

            await using var transaction = await db.Database.BeginTransactionAsync(ct);

            var order = 0;
            foreach (var section in incoming)
            {
                var row = byId[section.Id!.Value];
                row.SortOrder = order++;
                row.IsPublished = section.IsVisible ?? true;
                if (!string.IsNullOrWhiteSpace(section.Kind)) row.Kind = Kinds[section.Kind.Trim()];
                ApplyMedia(section.Media, row);

                await WriteSectionTextAsync(db, row, section.Translations, defaultLanguage, ct);

                await WriteItemsAsync(db, row, section.Items ?? Array.Empty<PlatformPageItemInput>(), defaultLanguage, ct);
            }

            page.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);

            return Results.Ok(new { saved = true, sections = order, updatedAt = page.UpdatedAt });
        })
        .WithName("UpdatePlatformPage")
        .RequireAuthorization()
        .RequireComponent(ComponentRegistry.PlatformContent);

        return app;
    }

    // ---------------------------------------------------------------- storage

    private static Task<SitePage?> LoadPageAsync(AppDbContext db, CancellationToken ct) =>
        db.SitePages
            .Include(p => p.Sections.OrderBy(s => s.SortOrder))
            .ThenInclude(s => s.Items.OrderBy(i => i.SortOrder))
            .FirstOrDefaultAsync(p => p.Slug == PageSlug, ct);

    private static async Task<List<Translation>> TranslationRowsAsync(AppDbContext db, IEnumerable<SiteSection> sections,
        CancellationToken ct)
    {
        var list = sections.ToList();
        var sectionIds = list.Select(s => s.Id.ToString()).ToList();
        var itemIds = list.SelectMany(s => s.Items).Select(i => i.Id.ToString()).ToList();
        if (sectionIds.Count == 0) return new List<Translation>();

        return await db.Translations.AsNoTracking()
            .Where(t => (t.Namespace == SectionNamespace && sectionIds.Contains(t.EntityKey))
                     || (t.Namespace == ItemNamespace && itemIds.Contains(t.EntityKey)))
            .ToListAsync(ct);
    }

    private static string? Row(IEnumerable<Translation> rows, string ns, string code, string key, string field) =>
        rows.FirstOrDefault(t => t.Namespace == ns
                              && t.LanguageCode == code
                              && t.EntityKey == key
                              && t.Field == field)?.Value is { Length: > 0 } value
            ? value
            : null;

    /// <summary>
    /// The default language's words live in the row's own columns, because every other reader in the product reads
    /// them there; every other language lives in the translations table. Both directions go through this pair, so the
    /// write and the read cannot disagree about where a word is.
    /// </summary>
    private static async Task WriteSectionTextAsync(AppDbContext db, SiteSection row,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string?>>? translations, string defaultLanguage,
        CancellationToken ct)
    {
        if (translations is null) return;
        var key = row.Id.ToString();
        foreach (var (code, fields) in translations)
        {
            if (fields is null) continue;
            var isDefault = string.Equals(code, defaultLanguage, StringComparison.OrdinalIgnoreCase);
            foreach (var (field, value) in fields)
            {
                var clean = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
                if (!isDefault)
                {
                    await UpsertAsync(db, code, SectionNamespace, key, field, clean, ct);
                    continue;
                }

                switch (field.ToLowerInvariant())
                {
                    case "eyebrow": row.Eyebrow = clean; break;
                    case "title": row.Title = clean ?? string.Empty; break;
                    case "subtitle": row.Subtitle = clean; break;
                    case "body": row.Body = clean; break;
                    case "actionlabel": row.ActionLabel = clean; break;
                    case "actionurl": row.ActionUrl = clean; break;
                }
            }
        }
    }

    private static async Task WriteItemTextAsync(AppDbContext db, SectionItem row,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string?>>? translations, string defaultLanguage,
        CancellationToken ct)
    {
        if (translations is null) return;
        var key = row.Id.ToString();
        foreach (var (code, fields) in translations)
        {
            if (fields is null) continue;
            var isDefault = string.Equals(code, defaultLanguage, StringComparison.OrdinalIgnoreCase);
            foreach (var (field, value) in fields)
            {
                var clean = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
                if (!isDefault)
                {
                    await UpsertAsync(db, code, ItemNamespace, key, field, clean, ct);
                    continue;
                }

                switch (field.ToLowerInvariant())
                {
                    case "title": row.Title = clean ?? string.Empty; break;
                    case "body": row.Body = clean; break;
                    case "label": row.Label = clean; break;
                    case "value": row.Value = clean; break;
                }
            }
        }
    }

    /// <summary>
    /// Items are the operator's to change: one with an id is edited, one without is added, and an item left out is
    /// removed with its translations, so a quote that is gone does not leave a translated one behind.
    /// </summary>
    private static async Task WriteItemsAsync(AppDbContext db, SiteSection row, IReadOnlyList<PlatformPageItemInput> items,
        string defaultLanguage, CancellationToken ct)
    {
        var existing = row.Items.ToDictionary(i => i.Id);
        var kept = new HashSet<Guid>();
        var order = 0;

        foreach (var input in items)
        {
            SectionItem item;
            if (input.Id is { } id && existing.TryGetValue(id, out var found))
            {
                item = found;
                kept.Add(id);
            }
            else
            {
                item = new SectionItem { TenantId = row.TenantId, SectionId = row.Id };
                db.SectionItems.Add(item);
            }

            item.SortOrder = order++;
            item.Url = string.IsNullOrWhiteSpace(input.Url) ? null : input.Url.Trim();
            ApplyMedia(input.Media, item);
            await WriteItemTextAsync(db, item, input.Translations, defaultLanguage, ct);
        }

        foreach (var (id, item) in existing)
        {
            if (kept.Contains(id)) continue;
            db.SectionItems.Remove(item);
            var key = id.ToString();
            var orphans = await db.Translations
                .Where(t => t.Namespace == ItemNamespace && t.EntityKey == key)
                .ToListAsync(ct);
            db.Translations.RemoveRange(orphans);
        }
    }

    private static async Task UpsertAsync(AppDbContext db, string code, string ns, string key, string field,
        string? value, CancellationToken ct)
    {
        var existing = await db.Translations.FirstOrDefaultAsync(
            t => t.LanguageCode == code && t.Namespace == ns && t.EntityKey == key && t.Field == field, ct);

        // An empty field means "this language shows the page's own words", so the row goes rather than being stored
        // blank: a stored blank would read as a translation somebody wrote and then emptied.
        if (value is null)
        {
            if (existing is not null) db.Translations.Remove(existing);
            return;
        }

        if (existing is null)
        {
            db.Translations.Add(new Translation
            {
                LanguageCode = code, Namespace = ns, EntityKey = key, Field = field, Value = value
            });
        }
        else
        {
            existing.Value = value;
            existing.UpdatedAt = DateTimeOffset.UtcNow;
        }
    }

    private static void ApplyMedia(PlatformPageMediaInput? media, SiteSection section)
    {
        section.MediaType = media?.Type?.Trim().ToLowerInvariant();
        section.ImageUrl = string.Equals(section.MediaType, "image", StringComparison.Ordinal) ? media!.Url!.Trim() : null;
        section.VideoUrl = string.Equals(section.MediaType, "video", StringComparison.Ordinal) ? media!.Url!.Trim() : null;
        section.PosterUrl = media?.PosterUrl?.Trim() is { Length: > 0 } poster ? poster : null;
    }

    private static void ApplyMedia(PlatformPageMediaInput? media, SectionItem item)
    {
        item.MediaType = media?.Type?.Trim().ToLowerInvariant();
        item.ImageUrl = string.Equals(item.MediaType, "image", StringComparison.Ordinal) ? media!.Url!.Trim() : null;
        item.VideoUrl = string.Equals(item.MediaType, "video", StringComparison.Ordinal) ? media!.Url!.Trim() : null;
        item.PosterUrl = media?.PosterUrl?.Trim() is { Length: > 0 } poster ? poster : null;
    }

    // ---------------------------------------------------------------- rules

    private static string? MediaError(PlatformPageMediaInput? media, string at)
    {
        if (media is null || string.IsNullOrWhiteSpace(media.Type)) return null;
        var type = media.Type.Trim().ToLowerInvariant();
        if (type is not ("image" or "video")) return $"{at}.type must be 'image', 'video' or null.";
        if (!IsMediaRef(media.Url)) return $"{at}.url must be a path, an assets/ path or an http(s) link.";
        if (!string.IsNullOrWhiteSpace(media.PosterUrl) && !IsMediaRef(media.PosterUrl))
            return $"{at}.posterUrl must be a path, an assets/ path or an http(s) link.";
        return null;
    }

    private static string? TextError(IReadOnlyDictionary<string, IReadOnlyDictionary<string, string?>>? translations,
        string[] allowed, HashSet<string> activeLanguages, string at)
    {
        if (translations is null) return null;
        foreach (var (code, fields) in translations)
        {
            if (!activeLanguages.Contains(code))
                return $"{at} carries a translation for '{code}', which is not a language this site runs.";
            if (fields is null) continue;
            foreach (var field in fields.Keys)
            {
                if (!allowed.Contains(field, StringComparer.OrdinalIgnoreCase))
                    return $"{at}.{code}.{field} is not a field this block carries ({string.Join(", ", allowed)}).";
            }
        }

        return null;
    }

    /// <summary>Where an item's one link goes: a path on this site, an anchor on the page, or an http(s) address.</summary>
    private static bool IsLink(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var trimmed = value.Trim();
        return trimmed.StartsWith('/')
            || trimmed.StartsWith('#')
            || (System.Uri.TryCreate(trimmed, UriKind.Absolute, out var link)
                && (link.Scheme == System.Uri.UriSchemeHttp || link.Scheme == System.Uri.UriSchemeHttps));
    }

    private static bool IsMediaRef(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var trimmed = value.Trim();
        return trimmed.StartsWith('/')
            || trimmed.StartsWith("assets/", StringComparison.OrdinalIgnoreCase)
            || (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps));
    }

    // ---------------------------------------------------------------- shapes

    private static object PublicPage(SitePage? page, IReadOnlyList<SiteSection> sections, string language,
        string defaultLanguage, List<Translation>? rows = null) => new
    {
        slug = PageSlug,
        updatedAt = page?.UpdatedAt,
        sections = sections.Select(s => new
        {
            id = s.Id,
            key = s.Key,
            kind = KindName(s.Kind),
            sortOrder = s.SortOrder,
            media = Media(s.MediaType, s.ImageUrl, s.VideoUrl, s.PosterUrl),
            text = Text(rows ?? new List<Translation>(), SectionNamespace, s.Id.ToString(), language, defaultLanguage,
                new Dictionary<string, string?>
                {
                    ["eyebrow"] = s.Eyebrow, ["title"] = s.Title, ["subtitle"] = s.Subtitle,
                    ["body"] = s.Body, ["actionLabel"] = s.ActionLabel, ["actionUrl"] = s.ActionUrl
                }, SectionFields),
            items = s.Items.OrderBy(i => i.SortOrder).Select(i => new
            {
                id = i.Id,
                sortOrder = i.SortOrder,
                url = i.Url,
                media = Media(i.MediaType, i.ImageUrl, i.VideoUrl, i.PosterUrl),
                text = Text(rows ?? new List<Translation>(), ItemNamespace, i.Id.ToString(), language, defaultLanguage,
                    new Dictionary<string, string?>
                    {
                        ["title"] = i.Title, ["body"] = i.Body, ["label"] = i.Label, ["value"] = i.Value
                    }, ItemFields)
            })
        })
    };

    private static object AdminSection(SiteSection s, List<Translation> rows, List<string> active, string defaultLanguage) => new
    {
        id = s.Id,
        key = s.Key,
        kind = KindName(s.Kind),
        sortOrder = s.SortOrder,
        isVisible = s.IsPublished,
        media = Media(s.MediaType, s.ImageUrl, s.VideoUrl, s.PosterUrl),
        translations = Translations(rows, SectionNamespace, s.Id.ToString(), active, defaultLanguage,
            new Dictionary<string, string?>
            {
                ["eyebrow"] = s.Eyebrow, ["title"] = s.Title, ["subtitle"] = s.Subtitle,
                ["body"] = s.Body, ["actionLabel"] = s.ActionLabel, ["actionUrl"] = s.ActionUrl
            }, SectionFields),
        items = s.Items.OrderBy(i => i.SortOrder).Select(i => new
        {
            id = i.Id,
            sortOrder = i.SortOrder,
            url = i.Url,
            media = Media(i.MediaType, i.ImageUrl, i.VideoUrl, i.PosterUrl),
            translations = Translations(rows, ItemNamespace, i.Id.ToString(), active, defaultLanguage,
                new Dictionary<string, string?>
                {
                    ["title"] = i.Title, ["body"] = i.Body, ["label"] = i.Label, ["value"] = i.Value
                }, ItemFields)
        }).ToList()
    };

    private static object Media(string? type, string? imageUrl, string? videoUrl, string? posterUrl)
    {
        var kind = type ?? (videoUrl is not null ? "video" : imageUrl is not null ? "image" : null);
        return new
        {
            type = kind,
            url = kind == "video" ? videoUrl : kind == "image" ? imageUrl : null,
            posterUrl
        };
    }

    /// <summary>One language's words, falling back field by field to the page's own, so a half-translated block still reads.</summary>
    private static Dictionary<string, string?> Text(List<Translation> rows, string ns, string key, string language,
        string defaultLanguage, Dictionary<string, string?> own, string[] fields)
    {
        var result = new Dictionary<string, string?>();
        foreach (var field in fields)
        {
            var value = string.Equals(language, defaultLanguage, StringComparison.OrdinalIgnoreCase)
                ? null
                : Row(rows, ns, language, key, field);
            result[field] = value ?? own[field];
        }

        return result;
    }

    /// <summary>Every language this page runs, each with every field, the page's own included.</summary>
    private static Dictionary<string, Dictionary<string, string?>> Translations(List<Translation> rows, string ns,
        string key, List<string> active, string defaultLanguage, Dictionary<string, string?> own, string[] fields)
    {
        var result = new Dictionary<string, Dictionary<string, string?>>(StringComparer.OrdinalIgnoreCase);
        foreach (var code in active)
        {
            var isDefault = string.Equals(code, defaultLanguage, StringComparison.OrdinalIgnoreCase);
            var texts = new Dictionary<string, string?>();
            foreach (var field in fields)
                texts[field] = isDefault ? own[field] : Row(rows, ns, code, key, field);
            result[code] = texts;
        }

        return result;
    }

    private static string KindName(SectionKind kind) => kind switch
    {
        SectionKind.Hero => "hero",
        SectionKind.FeaturedProperties => "featured-properties",
        SectionKind.Categories => "categories",
        SectionKind.Offering => "offering",
        SectionKind.Stats => "stats",
        SectionKind.Testimonials => "testimonials",
        SectionKind.Cta => "cta",
        SectionKind.Contact => "contact",
        SectionKind.Projects => "projects",
        SectionKind.RichText => "richtext",
        SectionKind.Gallery => "gallery",
        SectionKind.Team => "team",
        _ => "richtext"
    };
}

/// <summary>One picture or one video, and the frame a video shows before it plays.</summary>
public sealed record PlatformPageMediaInput(string? Type, string? Url, string? PosterUrl);

/// <summary>One item of a block as the console sends it. No id means a new item; a missing item means it is gone.</summary>
public sealed record PlatformPageItemInput(Guid? Id, PlatformPageMediaInput? Media, string? Url = null,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, string?>>? Translations = null);

/// <summary>One block as the console sends it. The block itself always exists; only its words, media and items change.</summary>
public sealed record PlatformPageSectionInput(Guid? Id, string? Key = null, string? Kind = null, bool? IsVisible = null,
    PlatformPageMediaInput? Media = null,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, string?>>? Translations = null,
    IReadOnlyList<PlatformPageItemInput>? Items = null);

/// <summary>The whole page as the console saves it: every block, in the order it renders.</summary>
public sealed record PlatformPageRequest(IReadOnlyList<PlatformPageSectionInput>? Sections);

/// <summary>The console's read: every block with every language, plus the languages this page runs.</summary>
public sealed record PlatformPageAdminDto(string Slug, DateTimeOffset UpdatedAt, IReadOnlyList<object> Sections,
    IReadOnlyList<string> Languages, string DefaultLanguage);
