namespace Enhance.Api.Features.Content;

public sealed record LanguageDto(string Code, string Name, string NativeName, bool IsRtl, bool IsDefault);

public sealed record SectionItemDto(Guid Id, string? Title, string? Body, string? Label, string? Value,
    string? Icon, string? ImageUrl, string? Url);

public sealed record SectionDto(Guid Id, string Key, string Kind, string? Eyebrow, string Title, string? Subtitle,
    string? Body, string? ImageUrl, string? ActionLabel, string? ActionUrl, IReadOnlyList<SectionItemDto> Items,
    string? DataJson = null, string? SecondaryLabel = null);

public sealed record PageDto(Guid Id, string Slug, string Title, string? MetaDescription, IReadOnlyList<SectionDto> Sections);

public sealed record NavItemDto(Guid Id, string Label, string Url);

/// <summary><c>Strings</c> carries the interface wording a workspace has rewritten for this language, so a
/// label on the site can be changed from the back office instead of a release.</summary>
public sealed record SiteContentDto(string Language, bool IsRtl, string DefaultLanguage,
    IReadOnlyList<LanguageDto> Languages, IReadOnlyDictionary<string, string> Settings,
    IReadOnlyList<NavItemDto> Navigation, IReadOnlyList<PageDto> Pages,
    IReadOnlyDictionary<string, string> Strings);

/// <summary>
/// The site's frame without its pages: what a visitor needs before the page they asked for. The landing page used to
/// download three complete page documents to render one of them, so this answers with the language, the menu, the
/// settings and the interface overrides only, and each page fetches its own document.
/// </summary>
public sealed record SiteSummaryDto(string Language, bool IsRtl, string DefaultLanguage,
    IReadOnlyList<LanguageDto> Languages, IReadOnlyDictionary<string, string> Settings,
    IReadOnlyList<NavItemDto> Navigation, IReadOnlyDictionary<string, string> Strings, bool HasPages);

public sealed record TranslationUpsert(string LanguageCode, string Namespace, string EntityKey, string Field, string Value);

public sealed record TranslationBatchRequest(IReadOnlyList<TranslationUpsert> Translations);

public sealed record TranslationDto(Guid Id, string LanguageCode, string Namespace, string EntityKey, string Field, string Value);

public sealed record MissingTranslationDto(string Namespace, string EntityKey, string Field, string DefaultValue);

public sealed record SectionItemUpsertRequest(string Language, string? Title, string? Body, string? Label, string? Value,
    string? Icon, string? ImageUrl, string? Url, int? SortOrder);

public sealed record SectionUpdateRequest(string Language, string? Eyebrow, string? Title, string? Subtitle, string? Body,
    string? ImageUrl, string? ActionLabel, string? ActionUrl, bool? IsPublished, int? SortOrder);
