using System.Text.Json;
using System.Text.Json.Nodes;
using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Features.Permissions;
using Enhance.Api.Features.Tenancy;
using Enhance.Api.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Enhance.Api.Features.Platform;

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
            ITenantContext tenant, IConfiguration config, ILoggerFactory loggers,
            CancellationToken ct, string? lang = null) =>
        {
            // The slider is the platform's own, and the console reads it through this route. A signed-in caller gets
            // the platform's slides whatever workspace their session belongs to, so the slider screen shows what it
            // edits; an anonymous visitor keeps the workspace their address resolves to, which for the platform's own
            // page is that same workspace and for anyone else is not this page at all.
            if (http.User.Identity?.IsAuthenticated == true &&
                await PlatformWorkspace.BindAsync(db, tenant, config,
                    loggers.CreateLogger("Enhance.Api.Platform.PlatformHero"), ct) is { } unbound) return unbound;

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
