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
/// What is on the page is the operator's to decide, and it is decided here and nowhere else. An edit changes the
/// blocks that are already there; adding a block and removing one are two explicit actions on this same request, so
/// there is still one writer and one document. An edit never creates or drops a block on its own: a page cannot gain
/// a block nobody asked for, and cannot lose one because a console sent a shorter list. Items inside a block work the
/// same way: they are added, removed and reordered here, and a removed item takes its translations with it.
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
        ["team"] = SectionKind.Team,
        // The two layouts the platform's own page draws: a full-bleed picture with its words on it, and a building
        // held still while lines scroll past it. They are kinds like any other, so the console can create one.
        ["showcase"] = SectionKind.Showcase,
        ["pinned"] = SectionKind.Pinned
    };

    /// <summary>
    /// The blocks a page cannot be without. The hero is the page's first screen and the words the page and its search
    /// listing are named from, so it is edited or switched off but never removed; everything else is the operator's.
    /// </summary>
    private static bool IsLocked(SiteSection section) => section.Kind == SectionKind.Hero;

    /// <summary>
    /// The key a new block gets when the console does not name one: the kind, then the kind and a number. Keys are how
    /// a block's translations are found, so they are unique on the page and they never change once a block exists.
    /// </summary>
    private static string UniqueKey(string kind, IEnumerable<string> taken)
    {
        var root = new string(kind.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        if (root.Length == 0) root = "block";
        var used = taken.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!used.Contains(root)) return root;
        for (var n = 2; ; n++)
        {
            var candidate = $"{root}-{n}";
            if (!used.Contains(candidate)) return candidate;
        }
    }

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
                sections.Select(s => AdminSection(s, rows, active, defaultLanguage,
                    canRemove: sections.Count > 1 && !IsLocked(s))).ToList(),
                active,
                defaultLanguage,
                // What the console may add: every kind the page can render, in the order the picker shows them.
                Kinds.Keys.ToList()));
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
            var actions = (request.AddBlock is null ? 0 : 1) + (request.RemoveBlock is null ? 0 : 1);
            if (actions > 1)
                return ApiResults.BadRequest("Send one block action per request: addBlock or removeBlock, never both.");
            if (actions == 0 && incoming.Count == 0)
                return ApiResults.BadRequest("sections is required: send every block on the page, in the order it renders.");

            var sections = page.Sections.ToList();
            var byId = sections.ToDictionary(s => s.Id);
            var byKey = sections.ToDictionary(s => s.Key, StringComparer.OrdinalIgnoreCase);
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

            // The two actions that change which blocks exist, checked here with everything else so a request is
            // refused whole rather than half applied.
            string? addKind = null;
            SiteSection? removeRow = null;

            if (request.AddBlock is not null)
            {
                var kindName = request.AddBlock.Kind?.Trim().ToLowerInvariant();
                if (kindName is null || !Kinds.ContainsKey(kindName))
                    return ApiResults.BadRequest(
                        $"addBlock.kind is required and must be one of {string.Join(", ", Kinds.Keys)}.");
                addKind = kindName;

                if (!string.IsNullOrWhiteSpace(request.AddBlock.AfterKey)
                    && !byKey.ContainsKey(request.AddBlock.AfterKey.Trim()))
                    return ApiResults.BadRequest(
                        $"addBlock.afterKey '{request.AddBlock.AfterKey}' is not a block on this page. Leave it out to put the new block first.");

                if (!string.IsNullOrWhiteSpace(request.AddBlock.Key))
                {
                    var wanted = request.AddBlock.Key.Trim();
                    if (!System.Text.RegularExpressions.Regex.IsMatch(wanted, "^[a-z0-9][a-z0-9-]{0,39}$"))
                        return ApiResults.BadRequest(
                            "addBlock.key must be lower case letters, digits and dashes, up to 40 characters, starting with a letter or a digit.");
                    if (byKey.ContainsKey(wanted))
                        return ApiResults.BadRequest(
                            $"addBlock.key '{wanted}' is already a block on this page. Leave it out and one is chosen from the kind.");
                }
            }

            if (request.RemoveBlock is not null)
            {
                if (string.IsNullOrWhiteSpace(request.RemoveBlock.Key)
                    || !byKey.TryGetValue(request.RemoveBlock.Key.Trim(), out var found))
                    return ApiResults.BadRequest(
                        $"removeBlock.key '{request.RemoveBlock.Key}' is not a block on this page.");

                if (request.RemoveBlock.Confirm != true)
                    return ApiResults.BadRequest(
                        $"Removing '{found.Key}' deletes the block, its items and every translation of them, and nothing puts them back. Send removeBlock.confirm = true to do it.");

                if (IsLocked(found))
                    return ApiResults.BadRequest(
                        "The hero block cannot be removed: it is the page's first screen, and the page and its search listing are named from its title. Edit it, or switch it off.");

                if (page.Sections.Count <= 1)
                    return ApiResults.BadRequest(
                        "The last block cannot be removed: a page with no blocks has nothing to show. Add a block first.");

                if (incoming.Any(section => section.Id == found.Id))
                    return ApiResults.BadRequest(
                        $"removeBlock.key '{found.Key}' is also in sections: one request cannot edit a block and remove it.");

                removeRow = found;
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

            SiteSection? added = null;
            string? removedKey = null;

            if (addKind is not null)
            {
                // Numbered from the page as it stands, so the new block can be placed between any two blocks whatever
                // order they were left in.
                var ordered = page.Sections.OrderBy(s => s.SortOrder).ThenBy(s => s.Key, StringComparer.Ordinal).ToList();
                for (var i = 0; i < ordered.Count; i++) ordered[i].SortOrder = i;

                var position = 0;
                if (!string.IsNullOrWhiteSpace(request.AddBlock!.AfterKey))
                    position = ordered.IndexOf(byKey[request.AddBlock.AfterKey!.Trim()]) + 1;

                foreach (var later in ordered.Where(s => s.SortOrder >= position)) later.SortOrder += 1;

                added = new SiteSection
                {
                    TenantId = page.TenantId,
                    PageId = page.Id,
                    Key = string.IsNullOrWhiteSpace(request.AddBlock.Key)
                        ? UniqueKey(addKind, ordered.Select(s => s.Key))
                        : request.AddBlock.Key.Trim().ToLowerInvariant(),
                    Kind = Kinds[addKind],
                    SortOrder = position,
                    // Empty and switched off: the public page does not change until the operator writes this block and
                    // shows it, which is the same promise every other block on the page keeps.
                    Title = string.Empty,
                    IsPublished = false
                };
                page.Sections.Add(added);
                db.SiteSections.Add(added);
            }

            if (removeRow is not null)
            {
                removedKey = removeRow.Key;
                foreach (var item in removeRow.Items.ToList())
                {
                    db.SectionItems.Remove(item);
                    var itemKey = item.Id.ToString();
                    var itemWords = await db.Translations
                        .Where(t => t.Namespace == ItemNamespace && t.EntityKey == itemKey)
                        .ToListAsync(ct);
                    db.Translations.RemoveRange(itemWords);
                }

                var sectionKey = removeRow.Id.ToString();
                var sectionWords = await db.Translations
                    .Where(t => t.Namespace == SectionNamespace && t.EntityKey == sectionKey)
                    .ToListAsync(ct);
                db.Translations.RemoveRange(sectionWords);

                page.Sections.Remove(removeRow);
                db.SiteSections.Remove(removeRow);

                var rest = page.Sections.OrderBy(s => s.SortOrder).ToList();
                for (var i = 0; i < rest.Count; i++) rest[i].SortOrder = i;
            }

            page.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);

            return Results.Ok(new
            {
                saved = true,
                sections = order,
                total = page.Sections.Count,
                updatedAt = page.UpdatedAt,
                added = added is null
                    ? null
                    : new { id = added.Id, key = added.Key, kind = KindName(added.Kind), sortOrder = added.SortOrder },
                removed = removedKey
            });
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

    private static object AdminSection(SiteSection s, List<Translation> rows, List<string> active, string defaultLanguage,
        bool canRemove) => new
    {
        id = s.Id,
        key = s.Key,
        kind = KindName(s.Kind),
        sortOrder = s.SortOrder,
        isVisible = s.IsPublished,
        canRemove,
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
        SectionKind.Showcase => "showcase",
        SectionKind.Pinned => "pinned",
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

/// <summary>
/// A block the console asks the page to gain: of which kind, and where. <c>AfterKey</c> is the block it goes under, and
/// leaving it out puts the new block first. <c>Key</c> is optional: leave it out and one is chosen from the kind.
/// </summary>
public sealed record PlatformPageAddBlock(string? Kind, string? AfterKey = null, string? Key = null);

/// <summary>
/// A block the console asks the page to lose. <c>Confirm</c> is the second click, and it is required: removing a block
/// deletes it, its items and every translation of them, and nothing in the console can put them back.
/// </summary>
public sealed record PlatformPageRemoveBlock(string? Key, bool? Confirm = null);

/// <summary>
/// The whole page as the console saves it: every block, in the order it renders. <c>AddBlock</c> and <c>RemoveBlock</c>
/// are the two actions that change which blocks exist, and one request carries at most one of them.
/// </summary>
public sealed record PlatformPageRequest(IReadOnlyList<PlatformPageSectionInput>? Sections,
    PlatformPageAddBlock? AddBlock = null, PlatformPageRemoveBlock? RemoveBlock = null);

/// <summary>The console's read: every block with every language, plus the languages this page runs.</summary>
public sealed record PlatformPageAdminDto(string Slug, DateTimeOffset UpdatedAt, IReadOnlyList<object> Sections,
    IReadOnlyList<string> Languages, string DefaultLanguage,
    /// <summary>Every kind of block this page can render, which is what the console offers when adding one.</summary>
    IReadOnlyList<string> Kinds);
