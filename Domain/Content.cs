namespace Enhance.Api.Domain;

public class SitePage : ITenantEntity
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Slug { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? MetaDescription { get; set; }
    public bool IsPublished { get; set; } = true;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public ICollection<SiteSection> Sections { get; set; } = new List<SiteSection>();
}

public class SiteSection : ITenantEntity
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PageId { get; set; }
    public SitePage? Page { get; set; }
    public string Key { get; set; } = string.Empty;
    public SectionKind Kind { get; set; } = SectionKind.RichText;
    public string? Eyebrow { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Subtitle { get; set; }
    public string? Body { get; set; }
    public string? ImageUrl { get; set; }
    /// <summary>"image", "video" or null: which of the two urls this block's media is, so the page never guesses.</summary>
    public string? MediaType { get; set; }
    public string? VideoUrl { get; set; }
    /// <summary>The frame a video shows before it plays.</summary>
    public string? PosterUrl { get; set; }
    public string? ActionLabel { get; set; }
    public string? ActionUrl { get; set; }
    public string? DataJson { get; set; }
    public int SortOrder { get; set; }
    public bool IsPublished { get; set; } = true;

    public ICollection<SectionItem> Items { get; set; } = new List<SectionItem>();
}

public class SectionItem : ITenantEntity
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SectionId { get; set; }
    public SiteSection? Section { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Body { get; set; }
    public string? Label { get; set; }
    public string? Value { get; set; }
    public string? Icon { get; set; }
    public string? ImageUrl { get; set; }
    /// <summary>"image", "video" or null, the same shape a section's media has.</summary>
    public string? MediaType { get; set; }
    public string? VideoUrl { get; set; }
    public string? PosterUrl { get; set; }
    public string? Url { get; set; }
    public int SortOrder { get; set; }
}

public class SiteSetting : ITenantEntity
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string Group { get; set; } = "general";
}

public class NavItem : ITenantEntity
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Label { get; set; } = string.Empty;
    public string Url { get; set; } = "/";
    public int SortOrder { get; set; }
    public bool IsPublished { get; set; } = true;
    public string? ParentKey { get; set; }
}

public class Language
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string NativeName { get; set; } = string.Empty;
    public bool IsRtl { get; set; }
    public bool IsDefault { get; set; }
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }
}

public class Translation : ITenantEntity
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public string LanguageCode { get; set; } = string.Empty;
    public Language? Language { get; set; }
    public string Namespace { get; set; } = string.Empty;
    public string EntityKey { get; set; } = string.Empty;
    public string Field { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
