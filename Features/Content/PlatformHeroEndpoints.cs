using System.Text.Json;
using System.Text.Json.Nodes;
using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Features.Permissions;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Content;

/// <summary>
/// The slider on the platform's own front page: the page at the root, the one a brokerage reads before it signs up.
/// It is not a workspace site, so it is not the workspace hero either - that one is a page section of a customer's
/// site, read at <c>/api/content/hero</c>. This is the operator's own marketing page, and the slides on it are the
/// operator's to change without a deploy.
///
/// The slides are section items of the <c>platform</c> page's <c>hero</c> section, which is the row the public page
/// already renders, so the page and this control cannot disagree. A page that has never been given slides answers
/// <c>isConfigured: false</c> with an empty list, and the front keeps its own built-in slider: adding this control
/// changes nothing on the page until somebody saves a slide.
///
/// The read is anonymous because the page it feeds is public. The write is behind <c>platform.hero</c>, a console
/// component that is on for the operator and off for everyone else until an admin grants it, which is the same shape
/// as the rest of the console.
/// </summary>
public static class PlatformHeroEndpoints
{
    /// <summary>The slug of the platform's own page, the one <see cref="PlatformCopy"/> seeds.</summary>
    public const string PageSlug = "platform";

    private const string HeroKey = "hero";
    private const string ItemNamespace = "sectionItem";
    private const string IntervalField = "intervalSeconds";

    /// <summary>Seconds a slide holds when nobody has said otherwise. The same number the page ships with.</summary>
    public const int DefaultIntervalSeconds = 7;

    /// <summary>What one slide holds. Eight is the most the page's controls can offer without crowding the dots.</summary>
    public const int MaxSlides = 8;

    public static IEndpointRouteBuilder MapPlatformHeroEndpoints(this IEndpointRouteBuilder app)
    {
        // What the page renders. One entry per slide, in the order the admin put them, in the language asked for;
        // a field with no translation in that language falls back to the page's own language rather than going blank,
        // which is the promise the admin screen makes when it says "leave it empty and this language shows the text".
        app.MapGet("/content/platform/hero", async (AppDbContext db, LanguageCatalog languages, HttpContext http,
            CancellationToken ct, string? lang = null) =>
        {
            var (language, _) = await languages.ResolveAsync(lang, http.Request.Headers.AcceptLanguage, ct);
            var defaultLanguage = await languages.DefaultCodeAsync(ct);

            var section = await LoadSectionAsync(db, ct);
            if (section is null || section.Items.Count == 0)
                return Results.Ok(new PlatformHeroDto(false, DefaultIntervalSeconds, Array.Empty<PlatformHeroSlideDto>()));

            var rows = await TranslationRowsAsync(db, section, ct);
            var isDefaultLanguage = string.Equals(language, defaultLanguage, StringComparison.OrdinalIgnoreCase);
            string Text(SectionItem item, string field, string? own) =>
                isDefaultLanguage ? own ?? string.Empty : Row(rows, language, item.Id, field) ?? own ?? string.Empty;

            return Results.Ok(new PlatformHeroDto(
                IsConfigured: true,
                IntervalSeconds: ReadInterval(section.DataJson),
                Slides: section.Items
                    .OrderBy(i => i.SortOrder)
                    .Select(i => new PlatformHeroSlideDto(i.Id, i.SortOrder, i.ImageUrl ?? string.Empty,
                        Text(i, "title", i.Title), Text(i, "body", i.Body), Text(i, "actionLabel", i.Label), i.Url ?? string.Empty))
                    .ToList()));
        })
        .WithName("GetPlatformHero")
        .AllowAnonymous();

        // The screen's read: every slide with the words it carries in each language, including the empty ones, so the
        // editor can show what a translator has not written yet instead of an empty field that looks saved.
        app.MapGet("/platform/hero", async (AppDbContext db, LanguageCatalog languages, CancellationToken ct) =>
        {
            var active = (await languages.ActiveAsync(ct)).Select(l => l.Code).ToList();
            var defaultLanguage = await languages.DefaultCodeAsync(ct);
            var section = await LoadSectionAsync(db, ct);
            if (section is null || section.Items.Count == 0)
                return Results.Ok(new PlatformHeroAdminDto(false, DefaultIntervalSeconds,
                    Array.Empty<PlatformHeroAdminSlideDto>(), active, defaultLanguage));

            var rows = await TranslationRowsAsync(db, section, ct);
            var slides = new List<PlatformHeroAdminSlideDto>();
            foreach (var item in section.Items.OrderBy(i => i.SortOrder))
            {
                var translations = new Dictionary<string, PlatformHeroTextDto>(StringComparer.OrdinalIgnoreCase);
                foreach (var code in active.Where(c => !string.Equals(c, defaultLanguage, StringComparison.OrdinalIgnoreCase)))
                {
                    var title = Row(rows, code, item.Id, "title");
                    var body = Row(rows, code, item.Id, "body");
                    var action = Row(rows, code, item.Id, "actionLabel");
                    if (title is null && body is null && action is null) continue;
                    translations[code] = new PlatformHeroTextDto(title, body, action);
                }

                slides.Add(new PlatformHeroAdminSlideDto(item.Id, item.SortOrder, item.ImageUrl ?? string.Empty,
                    item.Title, item.Body ?? string.Empty, item.Label ?? string.Empty, item.Url ?? string.Empty, translations));
            }

            return Results.Ok(new PlatformHeroAdminDto(true, ReadInterval(section.DataJson), slides, active, defaultLanguage));
        })
        .WithName("GetPlatformHeroAdmin")
        .RequireAuthorization()
        .RequireComponent(ComponentRegistry.PlatformHero);

        app.MapPut("/platform/hero", async (PlatformHeroRequest request, AppDbContext db, LanguageCatalog languages,
            CancellationToken ct) =>
        {
            var interval = request.IntervalSeconds ?? DefaultIntervalSeconds;
            if (interval is < 2 or > 20) return ApiResults.BadRequest("intervalSeconds must be between 2 and 20.");

            var slides = request.Slides ?? Array.Empty<PlatformHeroSlideInput>();
            if (slides.Count > MaxSlides) return ApiResults.BadRequest($"The slider holds at most {MaxSlides} slides.");

            var activeLanguages = (await languages.ActiveAsync(ct)).Select(l => l.Code)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var defaultLanguage = await languages.DefaultCodeAsync(ct);

            // Everything is checked before anything is written, so a bad slide is refused as a whole request rather
            // than half applied.
            for (var i = 0; i < slides.Count; i++)
            {
                var slide = slides[i];
                if (!IsImageRef(slide.ImageUrl))
                    return ApiResults.BadRequest($"slides[{i}].imageUrl must be a path, an assets/ path or an http(s) link.");
                if (string.IsNullOrWhiteSpace(slide.Title))
                    return ApiResults.BadRequest($"slides[{i}].title is required.");
                if (slide.Title.Trim().Length > 140)
                    return ApiResults.BadRequest($"slides[{i}].title must be at most 140 characters.");
                if (slide.Body is { Length: > 300 })
                    return ApiResults.BadRequest($"slides[{i}].body must be at most 300 characters.");
                if (slide.ActionLabel is { Length: > 40 })
                    return ApiResults.BadRequest($"slides[{i}].actionLabel must be at most 40 characters.");
                if (!string.IsNullOrWhiteSpace(slide.ActionLabel) && !IsLink(slide.ActionUrl))
                    return ApiResults.BadRequest($"slides[{i}].actionUrl must be a path, an anchor or an http(s) link when the slide has a button.");
                if (!string.IsNullOrWhiteSpace(slide.ActionUrl) && !IsLink(slide.ActionUrl))
                    return ApiResults.BadRequest($"slides[{i}].actionUrl must be a path, an anchor or an http(s) link.");

                if (slide.Translations is null) continue;
                foreach (var (code, text) in slide.Translations)
                {
                    if (!activeLanguages.Contains(code))
                        return ApiResults.BadRequest($"slides[{i}] carries a translation for '{code}', which is not a language this site runs.");
                    if (string.Equals(code, defaultLanguage, StringComparison.OrdinalIgnoreCase))
                        return ApiResults.BadRequest($"slides[{i}] carries a '{code}' translation, but {code} is the page's own language: write it on the slide itself.");
                    if (text is null) continue;
                    if (text.Title is { Length: > 140 }) return ApiResults.BadRequest($"slides[{i}].{code}.title must be at most 140 characters.");
                    if (text.Body is { Length: > 300 }) return ApiResults.BadRequest($"slides[{i}].{code}.body must be at most 300 characters.");
                    if (text.ActionLabel is { Length: > 40 }) return ApiResults.BadRequest($"slides[{i}].{code}.actionLabel must be at most 40 characters.");
                }
            }

            var page = await db.SitePages.FirstOrDefaultAsync(p => p.Slug == PageSlug, ct);
            if (page is null)
                return ApiResults.Conflict(
                    $"This workspace has no '{PageSlug}' page yet, so there is nothing for the slider to sit on. The page is written when the workspace is built or on the next start.");

            var section = await db.SiteSections
                .Include(s => s.Items.OrderBy(i => i.SortOrder))
                .FirstOrDefaultAsync(s => s.PageId == page.Id && s.Key == HeroKey, ct);
            if (section is null)
            {
                section = new SiteSection { PageId = page.Id, Key = HeroKey, Kind = SectionKind.Hero, SortOrder = 0, IsPublished = true };
                db.SiteSections.Add(section);
                await db.SaveChangesAsync(ct);
            }

            section.DataJson = WriteInterval(section.DataJson, interval);

            // The old slides' translations go with them: a slide that is gone must not leave a translated headline
            // behind for the next slide that happens to reuse its position.
            var oldIds = section.Items.Select(i => i.Id.ToString()).ToList();
            if (oldIds.Count > 0)
            {
                var orphaned = await db.Translations
                    .Where(t => t.Namespace == ItemNamespace && oldIds.Contains(t.EntityKey))
                    .ToListAsync(ct);
                db.Translations.RemoveRange(orphaned);
            }

            var stale = await db.SectionItems.Where(i => i.SectionId == section.Id).ToListAsync(ct);
            db.SectionItems.RemoveRange(stale);
            section.Items.Clear();

            var order = 1;
            var fresh = new List<SectionItem>();
            foreach (var slide in slides)
            {
                fresh.Add(new SectionItem
                {
                    TenantId = section.TenantId,
                    SectionId = section.Id,
                    ImageUrl = slide.ImageUrl!.Trim(),
                    Title = slide.Title!.Trim(),
                    Body = slide.Body?.Trim() ?? string.Empty,
                    Label = string.IsNullOrWhiteSpace(slide.ActionLabel) ? null : slide.ActionLabel!.Trim(),
                    Url = string.IsNullOrWhiteSpace(slide.ActionUrl) ? null : slide.ActionUrl!.Trim(),
                    SortOrder = order++
                });
            }

            db.SectionItems.AddRange(fresh);
            await db.SaveChangesAsync(ct);

            // Translations are written against the ids the insert just produced.
            foreach (var (slide, item) in slides.Zip(fresh))
            {
                if (slide.Translations is null) continue;
                foreach (var (code, text) in slide.Translations)
                {
                    if (text is null) continue;
                    await UpsertAsync(db, code, item.Id, "title", text.Title, ct);
                    await UpsertAsync(db, code, item.Id, "body", text.Body, ct);
                    await UpsertAsync(db, code, item.Id, "actionLabel", text.ActionLabel, ct);
                }
            }

            await db.SaveChangesAsync(ct);
            return Results.Ok(new { saved = true, sectionId = section.Id, slides = fresh.Count, intervalSeconds = interval });
        })
        .WithName("UpdatePlatformHero")
        .RequireAuthorization()
        .RequireComponent(ComponentRegistry.PlatformHero);

        return app;
    }

    // ---------------------------------------------------------------- storage

    private static Task<SiteSection?> LoadSectionAsync(AppDbContext db, CancellationToken ct) =>
        db.SiteSections.AsNoTracking()
            .Include(s => s.Items.OrderBy(i => i.SortOrder))
            .Where(s => s.Key == HeroKey && s.Page!.Slug == PageSlug)
            .OrderBy(s => s.SortOrder)
            .FirstOrDefaultAsync(ct);

    private static Task<List<Translation>> TranslationRowsAsync(AppDbContext db, SiteSection section, CancellationToken ct)
    {
        var ids = section.Items.Select(i => i.Id.ToString()).ToList();
        return db.Translations.AsNoTracking()
            .Where(t => t.Namespace == ItemNamespace && ids.Contains(t.EntityKey))
            .ToListAsync(ct);
    }

    private static string? Row(IEnumerable<Translation> rows, string code, Guid itemId, string field) =>
        rows.FirstOrDefault(t => t.LanguageCode == code
                              && t.EntityKey == itemId.ToString()
                              && t.Field == field)?.Value is { Length: > 0 } value
            ? value
            : null;

    private static async Task UpsertAsync(AppDbContext db, string code, Guid itemId, string field, string? value,
        CancellationToken ct)
    {
        var key = itemId.ToString();
        var existing = await db.Translations.FirstOrDefaultAsync(
            t => t.LanguageCode == code && t.Namespace == ItemNamespace && t.EntityKey == key && t.Field == field, ct);

        // An empty field means "this language shows the page's own words", so the row goes rather than being stored
        // blank: a stored blank would read as a translation somebody wrote and then emptied.
        if (string.IsNullOrWhiteSpace(value))
        {
            if (existing is not null) db.Translations.Remove(existing);
            return;
        }

        if (existing is null)
        {
            db.Translations.Add(new Translation
            {
                LanguageCode = code, Namespace = ItemNamespace, EntityKey = key, Field = field, Value = value.Trim()
            });
        }
        else
        {
            existing.Value = value.Trim();
            existing.UpdatedAt = DateTimeOffset.UtcNow;
        }
    }

    /// <summary>
    /// The interval lives in the section's DataJson next to whatever else is there, so this control owns one key and
    /// cannot drop a value another feature put in the same column.
    /// </summary>
    private static int ReadInterval(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return DefaultIntervalSeconds;
        try
        {
            var node = JsonNode.Parse(json) as JsonObject;
            var value = node?[IntervalField]?.GetValue<int>();
            return value is >= 2 and <= 20 ? value.Value : DefaultIntervalSeconds;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException)
        {
            return DefaultIntervalSeconds;
        }
    }

    private static string WriteInterval(string? json, int interval)
    {
        JsonObject node;
        try
        {
            node = JsonNode.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json) as JsonObject ?? new JsonObject();
        }
        catch (JsonException)
        {
            node = new JsonObject();
        }

        node[IntervalField] = interval;
        return node.ToJsonString(new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }

    // ---------------------------------------------------------------- rules

    /// <summary>A picture reference: a site path, the front's own assets folder, or an absolute http(s) link.</summary>
    private static bool IsImageRef(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var trimmed = value.Trim();
        return trimmed.StartsWith('/')
            || trimmed.StartsWith("assets/", StringComparison.OrdinalIgnoreCase)
            || IsAbsoluteHttp(trimmed);
    }

    /// <summary>Where a slide's one button goes: a path, an anchor on this page, or an absolute http(s) link.</summary>
    private static bool IsLink(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var trimmed = value.Trim();
        return trimmed.StartsWith('/') || trimmed.StartsWith('#') || IsAbsoluteHttp(trimmed);
    }

    private static bool IsAbsoluteHttp(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
}

/// <summary>One slide as the page renders it: the picture, the headline, the line under it and the one way in.</summary>
public sealed record PlatformHeroSlideDto(Guid Id, int SortOrder, string ImageUrl, string Title, string Body,
    string ActionLabel, string ActionUrl);

/// <summary>
/// What the landing page reads. <c>IsConfigured</c> is false until somebody saves a slide, and the page then keeps
/// its own built-in slider: this control never blanks a live page.
/// </summary>
public sealed record PlatformHeroDto(bool IsConfigured, int IntervalSeconds, IReadOnlyList<PlatformHeroSlideDto> Slides);

/// <summary>One slide's words in one language, as the editor saves and reads them.</summary>
public sealed record PlatformHeroTextDto(string? Title, string? Body, string? ActionLabel);

public sealed record PlatformHeroAdminSlideDto(Guid Id, int SortOrder, string ImageUrl, string Title, string Body,
    string ActionLabel, string ActionUrl, IReadOnlyDictionary<string, PlatformHeroTextDto> Translations);

/// <summary>The screen's read: the slides with every language they carry, plus the languages this site runs.</summary>
public sealed record PlatformHeroAdminDto(bool IsConfigured, int IntervalSeconds,
    IReadOnlyList<PlatformHeroAdminSlideDto> Slides, IReadOnlyList<string> Languages, string DefaultLanguage);

/// <summary>One slide as the editor sends it. Its own fields are the page's own language.</summary>
public sealed record PlatformHeroSlideInput(string? ImageUrl, string? Title, string? Body, string? ActionLabel,
    string? ActionUrl, IReadOnlyDictionary<string, PlatformHeroTextDto>? Translations = null);

/// <summary>The whole slider as the editor saves it: every slide, in order, plus how long each one holds.</summary>
public sealed record PlatformHeroRequest(int? IntervalSeconds, IReadOnlyList<PlatformHeroSlideInput>? Slides);
