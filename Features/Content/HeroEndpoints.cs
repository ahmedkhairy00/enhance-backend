using System.Text.Json;
using Enhance.Api.Features.Permissions;
using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Content;

/// <summary>
/// The hero is a page section like any other, so it inherits the translation pipeline, the tenant filter and the
/// publish flag. What this file adds is a shape an admin screen can actually edit: one headline, one subline, two
/// actions, a set of slides and an optional video, all of it read and written through a single pair of endpoints.
/// A workspace that has never touched the hero still renders a complete one, because the defaults below are
/// returned rather than an empty section.
/// </summary>
public static class HeroEndpoints
{
    private const string HeroKey = "hero";

    /// <summary>
    /// The three shapes an admin can pick for the hero. A hero with none of them saved keeps inferring its shape
    /// from the data, which is how every workspace rendered before this existed.
    /// </summary>
    private static readonly string[] HeroTypes = ["slider", "video", "basic"];
    private const string SectionNamespace = "section";
    private const string ItemNamespace = "sectionItem";

    private static readonly HeroDto Defaults = new(
        IsConfigured: false,
        Eyebrow: "Luxury real estate",
        Headline: "Homes worth the move",
        Subline: "A curated catalogue of homes, with verified pricing, honest photography and an advisor who answers.",
        Primary: new HeroActionDto("Browse properties", "/properties"),
        Secondary: new HeroActionDto("Talk to an advisor", "/#contact"),
        VideoUrl: null,
        IntervalMs: 7000,
        IsPublished: true,
        Type: null,
        Slides: new List<HeroSlideDto>
        {
            new(null, "/assets/images/hero-1.jpg", "New Cairo at dusk", 1),
            new(null, "/assets/images/hero-2.jpg", "Sheikh Zayed, west facing", 2),
            new(null, "/assets/images/hero-3.jpg", "North Coast, sea line", 3)
        });

    public static IEndpointRouteBuilder MapHeroEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/content/hero", async (AppDbContext db, LanguageCatalog languages, HttpContext http, CancellationToken ct, string? lang = null) =>
        {
            var (language, _) = await languages.ResolveAsync(lang, http.Request.Headers.AcceptLanguage, ct);
            var defaultLanguage = await languages.DefaultCodeAsync(ct);
            var loc = await Localizer.LoadAsync(db, language, defaultLanguage, new[] { SectionNamespace, ItemNamespace }, ct);

            var section = await LoadAsync(db, ct);
            if (section is null) return Results.Ok(Defaults);

            var extra = HeroExtra.Read(section.DataJson);

            // One hero, one language. The columns on the section hold the default language, and every other
            // language lives in a translation row; a field with no row in the requested language comes back empty
            // rather than in the default language, so an Arabic hero never carries an English button. The page
            // then uses its own translated default for that field.
            var isDefaultLanguage = string.Equals(language, defaultLanguage, StringComparison.OrdinalIgnoreCase);
            var rows = await db.Translations.AsNoTracking()
                .Where(t => t.Namespace == SectionNamespace || t.Namespace == ItemNamespace)
                .Where(t => t.EntityKey == section.Id.ToString() || section.Items.Select(i => i.Id.ToString()).Contains(t.EntityKey))
                .ToListAsync(ct);
            string? Copy(string field, string? own) => isDefaultLanguage ? own : Row(rows, language, section.Id, field);
            string? Caption(SectionItem item) => isDefaultLanguage ? item.Title : Row(rows, language, item.Id, "title");

            var secondaryLabel = Copy("secondaryLabel", extra.SecondaryLabel);
            return Results.Ok(new HeroDto(
                IsConfigured: true,
                Eyebrow: Copy("eyebrow", section.Eyebrow ?? "") ?? "",
                Headline: Copy("title", section.Title) ?? "",
                Subline: Copy("subtitle", section.Subtitle ?? "") ?? "",
                Primary: new HeroActionDto(
                    Copy("actionLabel", section.ActionLabel ?? Defaults.Primary.Label) ?? "",
                    section.ActionUrl ?? Defaults.Primary.Url),
                Secondary: secondaryLabel is null
                    ? (isDefaultLanguage ? Defaults.Secondary : null)
                    : new HeroActionDto(secondaryLabel, extra.SecondaryUrl ?? Defaults.Secondary!.Url),
                VideoUrl: extra.VideoUrl,
                IntervalMs: extra.IntervalMs,
                IsPublished: section.IsPublished,
                Slides: section.Items
                    .OrderBy(i => i.SortOrder)
                    .Select(i => new HeroSlideDto(i.Id, i.ImageUrl ?? "", Caption(i), i.SortOrder))
                    .ToList(),
                Type: extra.Type));
        })
        .WithName("GetHero")
        .AllowAnonymous();

        // Both gates stand: the Manager policy is the role floor, and the component is what an admin can hand to
        // somebody below it. Sales is refused by the policy, and the component can be granted or withdrawn.
        var admin = app.MapGroup("/admin/content").WithTags("Admin: Content").RequireAuthorization("Manager")
            .RequireComponent(ComponentRegistry.AdminContent);

        admin.MapGet("/hero", async (AppDbContext db, LanguageCatalog languages, CancellationToken ct) =>
        {
            var section = await LoadAsync(db, ct);
            if (section is null) return Results.Ok(Defaults);

            var extra = HeroExtra.Read(section.DataJson);
            var languagesActive = (await languages.ActiveAsync(ct)).Select(l => l.Code).ToList();
            var defaultLanguage = await languages.DefaultCodeAsync(ct);

            var rows = await db.Translations.AsNoTracking()
                .Where(t => (t.Namespace == SectionNamespace && t.EntityKey == section.Id.ToString())
                         || (t.Namespace == ItemNamespace && section.Items.Select(i => i.Id.ToString()).Contains(t.EntityKey)))
                .ToListAsync(ct);

            var translations = languagesActive
                .Where(code => !string.Equals(code, defaultLanguage, StringComparison.OrdinalIgnoreCase))
                .ToDictionary(
                    code => code,
                    code => new HeroTextDto(
                        Text(rows, code, section.Id, "eyebrow"),
                        Text(rows, code, section.Id, "title"),
                        Text(rows, code, section.Id, "subtitle"),
                        Text(rows, code, section.Id, "actionLabel"),
                        Text(rows, code, section.Id, "secondaryLabel")));

            return Results.Ok(new HeroDto(
                IsConfigured: true,
                Eyebrow: section.Eyebrow ?? "",
                Headline: section.Title,
                Subline: section.Subtitle ?? "",
                Primary: new HeroActionDto(section.ActionLabel ?? Defaults.Primary.Label, section.ActionUrl ?? Defaults.Primary.Url),
                Secondary: extra.SecondaryLabel is null ? Defaults.Secondary : new HeroActionDto(extra.SecondaryLabel, extra.SecondaryUrl ?? Defaults.Secondary!.Url),
                VideoUrl: extra.VideoUrl,
                IntervalMs: extra.IntervalMs,
                IsPublished: section.IsPublished,
                Slides: section.Items.OrderBy(i => i.SortOrder)
                    .Select(i => new HeroSlideDto(i.Id, i.ImageUrl ?? "", i.Title, i.SortOrder)).ToList(),
                Type: extra.Type,
                Translations: translations));
        })
        .WithName("GetHeroAdmin");

        admin.MapPut("/hero", async (HeroUpdateRequest request, AppDbContext db, LanguageCatalog languages, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Headline)) return ApiResults.BadRequest("headline is required.");
            if (string.IsNullOrWhiteSpace(request.PrimaryLabel)) return ApiResults.BadRequest("primaryLabel is required.");
            if (!IsUrl(request.PrimaryUrl)) return ApiResults.BadRequest("primaryUrl must be a path starting with / or an absolute http(s) URL.");
            if (request.SecondaryLabel is not null && !IsUrl(request.SecondaryUrl)) return ApiResults.BadRequest("secondaryUrl must be a path starting with / or an absolute http(s) URL.");
            if (request.VideoUrl is not null && !IsAbsoluteHttp(request.VideoUrl)) return ApiResults.BadRequest("videoUrl must be an absolute http(s) URL.");
            if (request.IntervalMs is < 2000 or > 20000) return ApiResults.BadRequest("intervalMs must be between 2000 and 20000.");

            // Null is a real answer: it means the workspace has not chosen, and the hero keeps inferring its shape.
            var heroType = string.IsNullOrWhiteSpace(request.Type) ? null : request.Type.Trim().ToLowerInvariant();
            if (heroType is not null && !HeroTypes.Contains(heroType))
                return ApiResults.BadRequest("type must be slider, video or basic.");

            var slides = request.Slides ?? Array.Empty<HeroSlideInput>();
            if (slides.Count > 8) return ApiResults.BadRequest("A hero holds at most 8 slides.");
            foreach (var slide in slides)
            {
                if (!IsUrl(slide.ImageUrl)) return ApiResults.BadRequest("Every slide needs an image path or URL.");
            }

            var activeLanguages = (await languages.ActiveAsync(ct)).Select(l => l.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (request.Translations is not null)
            {
                foreach (var code in request.Translations.Keys)
                {
                    if (!activeLanguages.Contains(code)) return ApiResults.BadRequest($"Unknown language '{code}'.");
                }
            }

            // The composed sections the front sends back are checked here, before anything is written, so a bad one
            // is refused as a whole request rather than half applied.
            var seeds = request.SeedSections ?? Array.Empty<HeroSeedSectionInput>();
            if (seeds.Count > 20) return ApiResults.BadRequest("seedSections holds at most 20 sections.");
            var seedKinds = new SectionKind[seeds.Count];
            for (var i = 0; i < seeds.Count; i++)
            {
                var seed = seeds[i];
                if (string.IsNullOrWhiteSpace(seed.Key)) return ApiResults.BadRequest($"seedSections[{i}] needs a key.");
                if (!Enum.TryParse<SectionKind>(seed.Kind, true, out seedKinds[i]))
                    return ApiResults.BadRequest($"seedSections[{i}].kind '{seed.Kind}' is not a section kind.");
                if (seed.Items is { Count: > 40 }) return ApiResults.BadRequest($"seedSections[{i}] holds at most 40 items.");
            }

            var section = await LoadAsync(db, ct);
            SitePage? emptyPage = null;
            if (section is null)
            {
                var page = await db.SitePages.OrderBy(p => p.Slug).FirstOrDefaultAsync(ct);
                if (page is null) return ApiResults.BadRequest("The site has no page to hold a hero yet.");

                // Read fresh, immediately before this request writes: the composed page is only worth writing into a
                // page that has nothing in it. A page that already has a section keeps exactly what it has, which is
                // also what makes the array idempotent - the hero this call creates is a section, so the next save
                // finds one and writes nothing.
                if (seeds.Count > 0 && !await db.SiteSections.AnyAsync(s => s.PageId == page.Id, ct)) emptyPage = page;

                section = new SiteSection { PageId = page.Id, Key = HeroKey, Kind = SectionKind.Hero, SortOrder = 0 };
                db.SiteSections.Add(section);
                await db.SaveChangesAsync(ct);
            }

            section.Eyebrow = request.Eyebrow;
            section.Title = request.Headline.Trim();
            section.Subtitle = request.Subline;
            section.ActionLabel = request.PrimaryLabel.Trim();
            section.ActionUrl = request.PrimaryUrl;
            section.IsPublished = request.IsPublished ?? true;
            section.DataJson = HeroExtra.Write(new HeroExtra(
                request.SecondaryLabel, request.SecondaryUrl, request.VideoUrl, request.IntervalMs ?? Defaults.IntervalMs, heroType));

            // Delete and insert through the set itself. Adding a slide through the loaded navigation left the
            // new row tracked as modified, so the save issued an UPDATE for a row that did not exist yet.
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
                    ImageUrl = slide.ImageUrl,
                    Title = slide.Caption ?? string.Empty,
                    SortOrder = order++
                });
            }
            db.SectionItems.AddRange(fresh);

            // The composed page the front was rendering, written only into a page that was empty a moment ago. The hero
            // itself is skipped: this request has just written one, and the page must not end up with two.
            var seeded = 0;
            if (emptyPage is not null)
            {
                var seedOrder = 1;
                for (var i = 0; i < seeds.Count; i++)
                {
                    var seed = seeds[i];
                    if (seedKinds[i] == SectionKind.Hero || string.Equals(seed.Key!.Trim(), HeroKey, StringComparison.OrdinalIgnoreCase))
                        continue;

                    var added = new SiteSection
                    {
                        TenantId = section.TenantId,
                        PageId = emptyPage.Id,
                        Key = seed.Key!.Trim(),
                        Kind = seedKinds[i],
                        Eyebrow = seed.Eyebrow,
                        Title = seed.Title ?? string.Empty,
                        Subtitle = seed.Subtitle,
                        Body = seed.Body,
                        ImageUrl = seed.ImageUrl,
                        ActionLabel = seed.ActionLabel,
                        ActionUrl = seed.ActionUrl,
                        DataJson = seed.DataJson,
                        SortOrder = seedOrder++,
                        IsPublished = true
                    };

                    var itemOrder = 1;
                    foreach (var item in seed.Items ?? Array.Empty<HeroSeedItemInput>())
                    {
                        added.Items.Add(new SectionItem
                        {
                            TenantId = section.TenantId,
                            Title = item.Title ?? string.Empty,
                            Body = item.Body,
                            Label = item.Label,
                            Value = item.Value,
                            Icon = item.Icon,
                            ImageUrl = item.ImageUrl,
                            Url = item.Url,
                            SortOrder = itemOrder++
                        });
                    }

                    db.SiteSections.Add(added);
                    seeded++;
                }
            }

            if (request.Translations is not null)
            {
                foreach (var (code, text) in request.Translations)
                {
                    await UpsertAsync(db, code, SectionNamespace, section.Id.ToString(), "eyebrow", text.Eyebrow, ct);
                    await UpsertAsync(db, code, SectionNamespace, section.Id.ToString(), "title", text.Headline, ct);
                    await UpsertAsync(db, code, SectionNamespace, section.Id.ToString(), "subtitle", text.Subline, ct);
                    await UpsertAsync(db, code, SectionNamespace, section.Id.ToString(), "actionLabel", text.PrimaryLabel, ct);
                    await UpsertAsync(db, code, SectionNamespace, section.Id.ToString(), "secondaryLabel", text.SecondaryLabel, ct);
                }
            }

            await db.SaveChangesAsync(ct);
            return Results.Ok(new { saved = true, sectionId = section.Id, slides = slides.Count, seeded });
        })
        .WithName("UpdateHeroAdmin");

        return app;
    }

    private static Task<SiteSection?> LoadAsync(AppDbContext db, CancellationToken ct) =>
        db.SiteSections
            .Include(s => s.Items.OrderBy(i => i.SortOrder))
            .Where(s => s.Key == HeroKey)
            .OrderBy(s => s.SortOrder)
            .FirstOrDefaultAsync(ct);

    private static string? Row(IEnumerable<Translation> rows, string code, Guid entityId, string field) =>
        rows.FirstOrDefault(t => t.LanguageCode == code
                              && t.Namespace == SectionNamespace
                              && t.EntityKey == entityId.ToString()
                              && t.Field == field)?.Value;

    private static string? Text(IEnumerable<Translation> rows, string code, Guid entityId, string field) =>
        rows.FirstOrDefault(t => t.LanguageCode == code
                              && t.Namespace == SectionNamespace
                              && t.EntityKey == entityId.ToString()
                              && t.Field == field)?.Value;

    private static async Task UpsertAsync(AppDbContext db, string code, string ns, string key, string field, string? value, CancellationToken ct)
    {
        if (value is null) return;
        var existing = await db.Translations.FirstOrDefaultAsync(
            t => t.LanguageCode == code && t.Namespace == ns && t.EntityKey == key && t.Field == field, ct);
        if (existing is null)
        {
            db.Translations.Add(new Translation { LanguageCode = code, Namespace = ns, EntityKey = key, Field = field, Value = value });
        }
        else
        {
            existing.Value = value;
            existing.UpdatedAt = DateTimeOffset.UtcNow;
        }
    }

    private static bool IsUrl(string? value) =>
        !string.IsNullOrWhiteSpace(value) && (value.StartsWith('/') || IsAbsoluteHttp(value));

    private static bool IsAbsoluteHttp(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    /// <summary>The parts of the hero that have no column of their own, kept together in the section's DataJson.</summary>
    private sealed record HeroExtra(string? SecondaryLabel, string? SecondaryUrl, string? VideoUrl, int IntervalMs, string? Type)
    {
        private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

        public static HeroExtra Read(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new(null, null, null, 7000, null);
            try
            {
                var parsed = JsonSerializer.Deserialize<HeroExtra>(json, Options);
                return parsed ?? new HeroExtra(null, null, null, 7000, null);
            }
            catch (JsonException)
            {
                return new HeroExtra(null, null, null, 7000, null);
            }
        }

        public static string Write(HeroExtra extra) => JsonSerializer.Serialize(extra, Options);
    }
}

public sealed record HeroActionDto(string Label, string Url);

public sealed record HeroSlideDto(Guid? Id, string ImageUrl, string? Caption, int SortOrder);

public sealed record HeroTextDto(string? Eyebrow, string? Headline, string? Subline, string? PrimaryLabel, string? SecondaryLabel);

public sealed record HeroDto(
    bool IsConfigured,
    string Eyebrow,
    string Headline,
    string Subline,
    HeroActionDto Primary,
    HeroActionDto? Secondary,
    string? VideoUrl,
    int IntervalMs,
    bool IsPublished,
    IReadOnlyList<HeroSlideDto> Slides,
    string? Type = null,
    IReadOnlyDictionary<string, HeroTextDto>? Translations = null);

public sealed record HeroSlideInput(string ImageUrl, string? Caption);

/// <summary>
/// One section of a composed page as the front sends it back. The shape is the public page's own section shape
/// (<see cref="SectionDto"/>), so the front posts what it is already rendering without translating it: an <c>id</c>
/// or any other field it carries is simply ignored here.
/// </summary>
public sealed record HeroSeedSectionInput(
    string? Key,
    string? Kind,
    string? Eyebrow,
    string? Title,
    string? Subtitle,
    string? Body,
    string? ImageUrl,
    string? ActionLabel,
    string? ActionUrl,
    IReadOnlyList<HeroSeedItemInput>? Items = null,
    string? DataJson = null);

public sealed record HeroSeedItemInput(string? Title, string? Body, string? Label, string? Value, string? Icon,
    string? ImageUrl, string? Url);

/// <summary>
/// What the hero screen saves. <paramref name="SeedSections"/> is the composed page the front is rendering, sent on a
/// hero save so a brand new workspace keeps it: it is written only when the page the hero lands on has no sections at
/// all, read from the database immediately before this request writes. After that first save the page always holds at
/// least the hero, so a later save finds sections and writes nothing. Null or empty behaves exactly as before.
/// </summary>
public sealed record HeroUpdateRequest(
    string? Eyebrow,
    string Headline,
    string Subline,
    string PrimaryLabel,
    string PrimaryUrl,
    string? SecondaryLabel,
    string? SecondaryUrl,
    string? VideoUrl,
    int? IntervalMs,
    bool? IsPublished,
    IReadOnlyList<HeroSlideInput>? Slides,
    IReadOnlyDictionary<string, HeroTextDto>? Translations,
    string? Type = null,
    IReadOnlyList<HeroSeedSectionInput>? SeedSections = null);
