using System.Text.Json;
using Enhance.Api.Common;
using Enhance.Api.Features.Permissions;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Enhance.Api.Features.Content;

public static class ContentEndpoints
{
    private static readonly string[] ContentNamespaces = { "setting", "page", "section", "sectionItem", "nav" };

    public static IEndpointRouteBuilder MapContentEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/content").WithTags("Content");

        // The shortest answer the landing makes and the one that changes least, but it gets the same treatment as the
        // frame and the page beside it: a file where two of three routes carry headers and one does not is a file
        // where the next person has to work out why, and the answer is never interesting.
        group.MapGet("/languages", async (LanguageCatalog languages, HttpContext http,
            IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions> json, CancellationToken ct) =>
        {
            var active = await languages.ActiveAsync(ct);
            return CachedContent.Result(http,
                active.Select(l => new LanguageDto(l.Code, l.Name, l.NativeName, l.IsRtl, l.IsDefault)).ToList(),
                json.Value.SerializerOptions);
        })
        .WithName("ListLanguages")
        .AllowAnonymous();

        // The team block's only honest source: the workspace's own staff accounts. Name and job title are public,
        // the email address never is, and the photograph only appears when someone uploaded one.
        group.MapGet("/team", async (AppDbContext db, CancellationToken ct) =>
        {
            // The block is "meet our advisors": the people a visitor would actually deal with, which is Sales and
            // Manager and nobody else. That is the owner's own answer, given on 21 December - Sales and Manager only,
            // no Owner, no Editor - and the block hides itself when nobody matches.
            //
            // It used to exclude the platform owner's role and show every other active account, which held only by
            // accident: a workspace whose Admin is not the platform owner published its own owner as an advisor, and
            // an Editor published too. Naming the roles that belong on the block is what makes the rule hold on every
            // workspace rather than on the ones that happen to be shaped like the platform's own.
            var shown = new[] { "Sales", "Manager" };
            var rows = await (from u in db.Users.AsNoTracking()
                              join ur in db.UserRoles on u.Id equals ur.UserId
                              join role in db.Roles on ur.RoleId equals role.Id
                              where u.IsActive && shown.Contains(role.Name)
                              select new { u.Id, u.FullName, u.JobTitle, u.AvatarUrl })
                             .Distinct()
                             .OrderBy(u => u.FullName)
                             .ToListAsync(ct);
            return Results.Ok(rows
                .Where(u => !string.IsNullOrWhiteSpace(u.FullName))
                .Select(u => new TeamMemberDto(u.FullName, u.JobTitle, u.AvatarUrl))
                .ToList());
        })
        .WithName("ListTeam")
        .AllowAnonymous();

        group.MapGet("/site", async (AppDbContext db, LanguageCatalog languages, HttpContext http,
            IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions> json, CancellationToken ct, string? lang = null) =>
        {
            var (language, isRtl) = await languages.ResolveAsync(lang, http.Request.Headers.AcceptLanguage, ct);
            var defaultLanguage = await languages.DefaultCodeAsync(ct);
            var loc = await Localizer.LoadAsync(db, language, defaultLanguage, ContentNamespaces, ct);
            var active = await languages.ActiveAsync(ct);

            var settings = await db.SiteSettings.AsNoTracking().ToListAsync(ct);
            var nav = await db.NavItems.AsNoTracking().Where(n => n.IsPublished).OrderBy(n => n.SortOrder).ToListAsync(ct);
            var pages = await db.SitePages.AsNoTracking()
                .Include(p => p.Sections.Where(s => s.IsPublished).OrderBy(s => s.SortOrder))
                .ThenInclude(s => s.Items.OrderBy(i => i.SortOrder))
                .Where(p => p.IsPublished)
                .OrderBy(p => p.Slug)
                .ToListAsync(ct);

            var strings = await db.Translations.AsNoTracking()
                .Where(t => t.Namespace == "ui" && t.LanguageCode == language)
                .Select(t => new { t.EntityKey, t.Value })
                .ToListAsync(ct);

            var dto = new SiteContentDto(
                language, isRtl, defaultLanguage,
                active.Select(l => new LanguageDto(l.Code, l.Name, l.NativeName, l.IsRtl, l.IsDefault)).ToList(),
                settings.ToDictionary(s => s.Key, s => loc.T("setting", s.Key, "value", s.Value)),
                nav.Select(n => new NavItemDto(n.Id, loc.T("nav", n.Id.ToString(), "label", n.Label), n.Url)).ToList(),
                pages.Select(p => MapPage(p, loc)).ToList(),
                strings.Where(s => !string.IsNullOrWhiteSpace(s.Value)).ToDictionary(s => s.EntityKey, s => s.Value));

            return CachedContent.Result(http, dto, json.Value.SerializerOptions);
        })
        .WithName("GetSiteContent")
        .AllowAnonymous();

        // The same frame without the pages. A visitor's landing page renders one page document and used to download
        // every published one to find it; this answers with everything else, so the page it wants is the only page it
        // fetches. The old route stays exactly as it was for anything that still reads it whole.
        group.MapGet("/site/summary", async (AppDbContext db, LanguageCatalog languages, HttpContext http,
            IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions> json, CancellationToken ct, string? lang = null) =>
        {
            var (language, isRtl) = await languages.ResolveAsync(lang, http.Request.Headers.AcceptLanguage, ct);
            var defaultLanguage = await languages.DefaultCodeAsync(ct);
            var loc = await Localizer.LoadAsync(db, language, defaultLanguage, ContentNamespaces, ct);
            var active = await languages.ActiveAsync(ct);

            var settings = await db.SiteSettings.AsNoTracking().ToListAsync(ct);
            var nav = await db.NavItems.AsNoTracking().Where(n => n.IsPublished).OrderBy(n => n.SortOrder).ToListAsync(ct);
            // The interface overrides are part of the frame, not of a page: every screen reads them, and dropping them
            // here would quietly un-translate a workspace that has rewritten its own labels.
            var strings = await db.Translations.AsNoTracking()
                .Where(t => t.Namespace == "ui" && t.LanguageCode == language)
                .Select(t => new { t.EntityKey, t.Value })
                .ToListAsync(ct);
            // Whether the workspace has pages of its own at all, which the site's menu uses to decide whether its
            // labels are the workspace's or the standing ones. One cheap question, and without it the summary would
            // change how a workspace's menu reads.
            var hasPages = await db.SitePages.AnyAsync(p => p.IsPublished, ct);

            var summary = new SiteSummaryDto(
                language, isRtl, defaultLanguage,
                active.Select(l => new LanguageDto(l.Code, l.Name, l.NativeName, l.IsRtl, l.IsDefault)).ToList(),
                settings.ToDictionary(s => s.Key, s => loc.T("setting", s.Key, "value", s.Value)),
                nav.Select(n => new NavItemDto(n.Id, loc.T("nav", n.Id.ToString(), "label", n.Label), n.Url)).ToList(),
                strings.Where(s => !string.IsNullOrWhiteSpace(s.Value)).ToDictionary(s => s.EntityKey, s => s.Value),
                hasPages);

            return CachedContent.Result(http, summary, json.Value.SerializerOptions);
        })
        .WithName("GetSiteSummary")
        .AllowAnonymous();

        group.MapGet("/pages/{slug}", async (string slug, AppDbContext db, LanguageCatalog languages, HttpContext http,
            IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions> json, CancellationToken ct, string? lang = null) =>
        {
            var (language, _) = await languages.ResolveAsync(lang, http.Request.Headers.AcceptLanguage, ct);
            var defaultLanguage = await languages.DefaultCodeAsync(ct);
            var loc = await Localizer.LoadAsync(db, language, defaultLanguage, ContentNamespaces, ct);

            var page = await db.SitePages.AsNoTracking()
                .Include(p => p.Sections.Where(s => s.IsPublished).OrderBy(s => s.SortOrder))
                .ThenInclude(s => s.Items.OrderBy(i => i.SortOrder))
                .FirstOrDefaultAsync(p => p.Slug == slug && p.IsPublished, ct);

            if (page is null) return ApiResults.NotFound($"Page '{slug}' was not found.");
            return CachedContent.Result(http, MapPage(page, loc), json.Value.SerializerOptions);
        })
        .WithName("GetContentPage")
        .AllowAnonymous();

        // Both gates stand: the Manager policy is the role floor, and the component is what an admin can hand to
        // somebody below it. Sales is refused by the policy, and the component can be granted or withdrawn.
        var admin = app.MapGroup("/admin/content").WithTags("Admin: Content").RequireAuthorization("Manager")
            .RequireComponent(ComponentRegistry.AdminContent);

        // The console edits a page one language at a time, so this read answers in the language it is asked for, the
        // same way the public read does. Without the language the screen showed the default-language text while every
        // save wrote the language in the dropdown: an owner typing Arabic was reading English over his own words, and
        // changing the dropdown reloaded nothing.
        admin.MapGet("/pages/{slug}", async (string slug, AppDbContext db, LanguageCatalog languages, HttpContext http,
            CancellationToken ct, string? lang = null) =>
        {
            var (language, _) = await languages.ResolveAsync(lang, http.Request.Headers.AcceptLanguage, ct);
            var defaultLanguage = await languages.DefaultCodeAsync(ct);
            var loc = await Localizer.LoadAsync(db, language, defaultLanguage, ContentNamespaces, ct);

            var page = await db.SitePages.AsNoTracking()
                .Include(p => p.Sections.OrderBy(s => s.SortOrder))
                .ThenInclude(s => s.Items.OrderBy(i => i.SortOrder))
                .FirstOrDefaultAsync(p => p.Slug == slug, ct);
            if (page is null) return ApiResults.NotFound($"Page '{slug}' was not found.");
            return Results.Ok(MapPage(page, loc));
        });

        admin.MapGet("/pages", async (AppDbContext db, CancellationToken ct) =>
        {
            var pages = await db.SitePages.AsNoTracking()
                .Include(p => p.Sections)
                .OrderBy(p => p.Slug)
                .ToListAsync(ct);
            return Results.Ok(pages.Select(p => new
            {
                p.Id,
                p.Slug,
                p.Title,
                p.IsPublished,
                Sections = p.Sections.Count
            }).ToList());
        })
        .WithName("ListContentPagesAdmin");

        admin.MapPut("/sections/{id:guid}", async (Guid id, SectionUpdateRequest request, AppDbContext db, CancellationToken ct) =>
        {
            var section = await db.SiteSections.FirstOrDefaultAsync(s => s.Id == id, ct);
            if (section is null) return ApiResults.NotFound("Section not found.");

            var language = string.IsNullOrWhiteSpace(request.Language) ? "en" : request.Language;
            if (language == "en")
            {
                if (request.Eyebrow is not null) section.Eyebrow = request.Eyebrow;
                if (request.Title is not null) section.Title = request.Title;
                if (request.Subtitle is not null) section.Subtitle = request.Subtitle;
                if (request.Body is not null) section.Body = request.Body;
                if (request.ImageUrl is not null) section.ImageUrl = request.ImageUrl;
                if (request.ActionLabel is not null) section.ActionLabel = request.ActionLabel;
                if (request.ActionUrl is not null) section.ActionUrl = request.ActionUrl;
            }
            if (request.IsPublished.HasValue) section.IsPublished = request.IsPublished.Value;
            if (request.SortOrder.HasValue) section.SortOrder = request.SortOrder.Value;

            if (language != "en")
            {
                var fields = new (string Field, string? Value)[]
                {
                    ("eyebrow", request.Eyebrow), ("title", request.Title), ("subtitle", request.Subtitle),
                    ("body", request.Body), ("actionLabel", request.ActionLabel)
                };
                foreach (var (field, value) in fields.Where(f => f.Value is not null))
                    await UpsertTranslationAsync(db, language, "section", section.Id.ToString(), field, value!, ct);
            }

            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        admin.MapPost("/sections/{id:guid}/items", async (Guid id, SectionItemUpsertRequest request, AppDbContext db, CancellationToken ct) =>
        {
            var section = await db.SiteSections.Include(s => s.Items).FirstOrDefaultAsync(s => s.Id == id, ct);
            if (section is null) return ApiResults.NotFound("Section not found.");

            var language = string.IsNullOrWhiteSpace(request.Language) ? "en" : request.Language;
            var item = new SectionItem
            {
                SectionId = id,
                SortOrder = request.SortOrder ?? (section.Items.Count == 0 ? 0 : section.Items.Max(i => i.SortOrder) + 1)
            };

            if (language == "en")
            {
                item.Title = request.Title ?? string.Empty;
                item.Body = request.Body;
                item.Label = request.Label;
                item.Value = request.Value;
                item.Icon = request.Icon;
                item.ImageUrl = request.ImageUrl;
                item.Url = request.Url;
            }

            db.SectionItems.Add(item);

            if (language != "en")
                foreach (var (field, value) in ItemTranslationFields(request).Where(f => f.Value is not null))
                    await UpsertTranslationAsync(db, language, "sectionItem", item.Id.ToString(), field, value!, ct);

            await db.SaveChangesAsync(ct);
            return Results.Ok(new SectionItemDto(item.Id, item.Title, item.Body, item.Label, item.Value, item.Icon, item.ImageUrl, item.Url));
        })
        .WithName("CreateSectionItem");

        admin.MapPut("/sections/{id:guid}/items/{itemId:guid}", async (Guid id, Guid itemId, SectionItemUpsertRequest request,
            AppDbContext db, CancellationToken ct) =>
        {
            var item = await db.SectionItems.FirstOrDefaultAsync(i => i.Id == itemId && i.SectionId == id, ct);
            if (item is null) return ApiResults.NotFound("Item not found.");

            var language = string.IsNullOrWhiteSpace(request.Language) ? "en" : request.Language;
            if (language == "en")
            {
                if (request.Title is not null) item.Title = request.Title;
                if (request.Body is not null) item.Body = request.Body;
                if (request.Label is not null) item.Label = request.Label;
                if (request.Value is not null) item.Value = request.Value;
                if (request.Icon is not null) item.Icon = request.Icon;
                if (request.ImageUrl is not null) item.ImageUrl = request.ImageUrl;
                if (request.Url is not null) item.Url = request.Url;
            }
            if (request.SortOrder.HasValue) item.SortOrder = request.SortOrder.Value;

            if (language != "en")
                foreach (var (field, value) in ItemTranslationFields(request).Where(f => f.Value is not null))
                    await UpsertTranslationAsync(db, language, "sectionItem", item.Id.ToString(), field, value!, ct);

            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        })
        .WithName("UpdateSectionItem");

        admin.MapDelete("/sections/{id:guid}/items/{itemId:guid}", async (Guid id, Guid itemId, AppDbContext db, CancellationToken ct) =>
        {
            var item = await db.SectionItems.FirstOrDefaultAsync(i => i.Id == itemId && i.SectionId == id, ct);
            if (item is null) return ApiResults.NotFound("Item not found.");
            db.SectionItems.Remove(item);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        })
        .WithName("DeleteSectionItem");

        admin.MapGet("/translations", async (AppDbContext db, CancellationToken ct,
            string? language = null, string? ns = null, string? key = null, int take = 200) =>
        {
            var query = db.Translations.AsNoTracking().AsQueryable();
            if (!string.IsNullOrWhiteSpace(language)) query = query.Where(t => t.LanguageCode == language);
            if (!string.IsNullOrWhiteSpace(ns)) query = query.Where(t => t.Namespace == ns);
            if (!string.IsNullOrWhiteSpace(key)) query = query.Where(t => t.EntityKey == key);
            var items = await query.OrderBy(t => t.Namespace).ThenBy(t => t.EntityKey).Take(Math.Min(take, 1000)).ToListAsync(ct);
            return Results.Ok(items.Select(t => new TranslationDto(t.Id, t.LanguageCode, t.Namespace, t.EntityKey, t.Field, t.Value)).ToList());
        });

        admin.MapPost("/translations", async (TranslationBatchRequest request, AppDbContext db, LanguageCatalog languages, CancellationToken ct) =>
        {
            var active = (await languages.ActiveAsync(ct)).Select(l => l.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var saved = 0;
            foreach (var item in request.Translations)
            {
                if (!active.Contains(item.LanguageCode))
                    return new FieldErrors().Custom("languageCode", true, $"Unknown language '{item.LanguageCode}'.")
                        .Code("languageCode", "translation.language_unknown").Problem();
                if (string.IsNullOrWhiteSpace(item.Namespace) || string.IsNullOrWhiteSpace(item.EntityKey) || string.IsNullOrWhiteSpace(item.Field))
                    return new FieldErrors()
                        .Custom("namespace", string.IsNullOrWhiteSpace(item.Namespace), "namespace is required.")
                        .Custom("entityKey", string.IsNullOrWhiteSpace(item.EntityKey), "entityKey is required.")
                        .Custom("field", string.IsNullOrWhiteSpace(item.Field), "field is required.")
                        .Code("namespace", "translation.namespace_required")
                        .Problem();
                await UpsertTranslationAsync(db, item.LanguageCode, item.Namespace, item.EntityKey, item.Field, item.Value, ct);
                saved++;
            }
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { saved });
        });

        // A wrong translation used to be permanent. The row could be written and overwritten through the batch POST,
        // and nothing could remove it, so a brokerage that typed the wrong Arabic title had no way back to the text
        // the record itself carries - the fallback exists in the read, but only a delete can reach it again.
        admin.MapDelete("/translations/{id:guid}", async (Guid id, AppDbContext db, CancellationToken ct) =>
        {
            var row = await db.Translations.FirstOrDefaultAsync(t => t.Id == id, ct);
            if (row is null) return ApiResults.NotFound("Translation not found.");
            db.Translations.Remove(row);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        })
        .WithName("DeleteTranslation");

        admin.MapGet("/missing", async (AppDbContext db, LanguageCatalog languages, CancellationToken ct, string? language = null, int take = 200) =>
        {
            var target = language ?? (await languages.ActiveAsync(ct)).FirstOrDefault(l => !l.IsDefault)?.Code ?? "ar";
            var defaultLanguage = await languages.DefaultCodeAsync(ct);
            var missing = new List<MissingTranslationDto>();

            var existing = (await db.Translations.AsNoTracking()
                .Where(t => t.LanguageCode == target)
                .Select(t => new { t.Namespace, t.EntityKey, t.Field })
                .ToListAsync(ct))
                .Select(x => $"{x.Namespace}|{x.EntityKey}|{x.Field}")
                .ToHashSet();

            foreach (var setting in await db.SiteSettings.AsNoTracking().ToListAsync(ct))
                AddIfMissing(missing, existing, "setting", setting.Key, "value", setting.Value);
            foreach (var nav in await db.NavItems.AsNoTracking().ToListAsync(ct))
                AddIfMissing(missing, existing, "nav", nav.Id.ToString(), "label", nav.Label);
            foreach (var page in await db.SitePages.AsNoTracking().ToListAsync(ct))
                AddIfMissing(missing, existing, "page", page.Id.ToString(), "title", page.Title);
            foreach (var section in await db.SiteSections.AsNoTracking().ToListAsync(ct))
            {
                AddIfMissing(missing, existing, "section", section.Id.ToString(), "title", section.Title);
                if (!string.IsNullOrWhiteSpace(section.Subtitle))
                    AddIfMissing(missing, existing, "section", section.Id.ToString(), "subtitle", section.Subtitle);
                if (!string.IsNullOrWhiteSpace(section.Body))
                    AddIfMissing(missing, existing, "section", section.Id.ToString(), "body", section.Body);
            }
            foreach (var item in await db.SectionItems.AsNoTracking().ToListAsync(ct))
            {
                if (!string.IsNullOrWhiteSpace(item.Title))
                    AddIfMissing(missing, existing, "sectionItem", item.Id.ToString(), "title", item.Title);
                if (!string.IsNullOrWhiteSpace(item.Body))
                    AddIfMissing(missing, existing, "sectionItem", item.Id.ToString(), "body", item.Body);
            }

            return Results.Ok(new { language = target, defaultLanguage, count = missing.Count, items = missing.Take(take).ToList() });
        });

        return app;
    }

    private static IEnumerable<(string Field, string? Value)> ItemTranslationFields(SectionItemUpsertRequest request) => new[]
    {
        ("title", request.Title),
        ("body", request.Body),
        ("label", request.Label),
        ("value", request.Value)
    };

    private static void AddIfMissing(List<MissingTranslationDto> missing, HashSet<string> existing,
        string ns, string key, string field, string value)
    {
        if (existing.Contains($"{ns}|{key}|{field}")) return;
        missing.Add(new MissingTranslationDto(ns, key, field, value));
    }

    private static async Task UpsertTranslationAsync(AppDbContext db, string language, string ns, string entityKey, string field, string value, CancellationToken ct)
    {
        var existing = await db.Translations
            .FirstOrDefaultAsync(t => t.LanguageCode == language && t.Namespace == ns && t.EntityKey == entityKey && t.Field == field, ct);
        if (existing is null)
        {
            db.Translations.Add(new Translation
            {
                LanguageCode = language,
                Namespace = ns,
                EntityKey = entityKey,
                Field = field,
                Value = value
            });
        }
        else
        {
            existing.Value = value;
            existing.UpdatedAt = DateTimeOffset.UtcNow;
        }
    }

    private static PageDto MapPage(SitePage page, Localizer loc)
    {
        var pageKey = page.Id.ToString();
        return new PageDto(page.Id, page.Slug,
            loc.T("page", pageKey, "title", page.Title),
            loc.T("page", pageKey, "metaDescription", page.MetaDescription),
            page.Sections.Where(s => s.IsPublished).OrderBy(s => s.SortOrder).Select(s =>
            {
                var key = s.Id.ToString();
                // The hero's second button is a label like any other, and a page that draws one needs it in the
                // language the visitor asked for. It lives in the section's settings for the default language, the
                // same place the landing hero keeps it, so the field is read from there and then looked up by name.
                return new SectionDto(s.Id, s.Key, s.Kind.ToString().ToLowerInvariant(),
                    loc.T("section", key, "eyebrow", s.Eyebrow),
                    loc.T("section", key, "title", s.Title),
                    loc.T("section", key, "subtitle", s.Subtitle),
                    loc.T("section", key, "body", s.Body),
                    s.ImageUrl,
                    loc.T("section", key, "actionLabel", s.ActionLabel),
                    s.ActionUrl,
                    s.Items.OrderBy(i => i.SortOrder).Select(i => new SectionItemDto(i.Id,
                        loc.T("sectionItem", i.Id.ToString(), "title", i.Title),
                        loc.T("sectionItem", i.Id.ToString(), "body", i.Body),
                        loc.T("sectionItem", i.Id.ToString(), "label", i.Label),
                        loc.T("sectionItem", i.Id.ToString(), "value", i.Value),
                        i.Icon, i.ImageUrl, i.Url)).ToList(), LocalizeSettings(loc, key, s.DataJson),
                    loc.T("section", key, "secondaryLabel", SecondaryLabelIn(s.DataJson)));
            }).ToList());
    }

    /// <summary>
    /// The second button's label in the section's own settings, which is where the landing hero keeps it. Read here so
    /// the default language has a value to fall back on; a settings blob that will not parse is no label rather than
    /// an exception, because a page that cannot be read is worse than a button with no label.
    /// </summary>
    private static string? SecondaryLabelIn(string? dataJson)
    {
        if (string.IsNullOrWhiteSpace(dataJson)) return null;
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(dataJson);
            return document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                   && document.RootElement.TryGetProperty("secondaryLabel", out var label)
                   && label.ValueKind == System.Text.Json.JsonValueKind.String
                ? label.GetString()
                : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The landing hero keeps its second button inside the section's settings rather than in a column of its own, and
    /// the seeder writes a translation row for it under the same key as every other section field. Returning the
    /// settings untouched left that button reading English in all four other languages while the row sat in the
    /// database unused, so every string member is looked up by its own name and left alone when there is no row.
    /// A settings blob that will not parse is returned as it is: a section that cannot be read is worse than one
    /// button in the wrong language.
    /// </summary>
    private static string? LocalizeSettings(Localizer loc, string sectionKey, string? dataJson)
    {
        if (string.IsNullOrWhiteSpace(dataJson) || loc.Language == loc.DefaultLanguage) return dataJson;
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(dataJson) is not System.Text.Json.Nodes.JsonObject settings)
                return dataJson;

            var changed = false;
            foreach (var (name, node) in settings.ToList())
            {
                if (node is not System.Text.Json.Nodes.JsonValue value || !value.TryGetValue<string>(out var text)
                    || string.IsNullOrWhiteSpace(text)) continue;
                var translated = loc.T("section", sectionKey, name, text);
                if (string.Equals(translated, text, StringComparison.Ordinal)) continue;
                settings[name] = translated;
                changed = true;
            }
            return changed ? settings.ToJsonString() : dataJson;
        }
        catch (System.Text.Json.JsonException)
        {
            return dataJson;
        }
    }
}

public sealed record TeamMemberDto(string FullName, string? JobTitle, string? AvatarUrl);
