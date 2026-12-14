namespace Enhance.Api.Domain;

public class MediaAsset : ITenantEntity
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public MediaKind Kind { get; set; } = MediaKind.Image;
    public MediaStatus Status { get; set; } = MediaStatus.Pending;
    public string StorageKey { get; set; } = string.Empty;

    /// <summary>The store's own id for this file, when it has one (ImageKit does). Delete needs it.</summary>
    public string? StorageFileId { get; set; }

    /// <summary>The address this file is read from, absolute. A row that carries one is served from it, so moving the
    /// store is a per-row fact rather than a moment when every picture points somewhere empty.</summary>
    public string? StorageUrl { get; set; }
    public string OriginalFileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = "application/octet-stream";
    public long SizeBytes { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public double? DurationSeconds { get; set; }
    public string? Lqip { get; set; }
    public string? PosterKey { get; set; }
    public string? PosterFileId { get; set; }
    public string? PosterUrl { get; set; }
    public string? Error { get; set; }
    public int SortOrder { get; set; }
    public bool IsCover { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public Guid? PropertyId { get; set; }
    public Property? Property { get; set; }

    public Guid? ProjectId { get; set; }
    public Project? Project { get; set; }

    public ICollection<MediaVariant> Variants { get; set; } = new List<MediaVariant>();
}

public class MediaVariant : ITenantEntity
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid MediaAssetId { get; set; }
    public MediaAsset? MediaAsset { get; set; }
    public string Label { get; set; } = string.Empty;
    public string StorageKey { get; set; } = string.Empty;
    public string? StorageFileId { get; set; }
    public string? StorageUrl { get; set; }
    public string ContentType { get; set; } = "image/webp";
    public int Width { get; set; }
    public int Height { get; set; }
    public long SizeBytes { get; set; }
}
