namespace Enhance.Api.Domain;

public enum UploadSessionStatus { Open = 0, Completed = 1, Aborted = 2, Expired = 3 }

/// <summary>A resumable chunked upload. The bytes land in a temp folder until every part is in.</summary>
public class UploadSession : ITenantEntity
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? UserId { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public int ChunkSize { get; set; }
    public int TotalChunks { get; set; }
    public string? Checksum { get; set; }
    public UploadSessionStatus Status { get; set; } = UploadSessionStatus.Open;
    public Guid? PropertyId { get; set; }
    public Guid? ProjectId { get; set; }
    public bool IsCover { get; set; }
    public int SortOrder { get; set; }
    public Guid? MediaAssetId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>Turns one frontend component on or off for a role or a single user. User beats role, role beats the default.</summary>
public class ComponentPermission : ITenantEntity
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public string ComponentKey { get; set; } = string.Empty;
    public string? RoleName { get; set; }
    public Guid? UserId { get; set; }
    public bool IsVisible { get; set; } = true;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Who last wrote this row. Null on rows written before the column existed.</summary>
    public Guid? UpdatedByUserId { get; set; }
}
