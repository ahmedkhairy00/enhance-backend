namespace Enhance.Api.Domain;

/// <summary>
/// The company that develops a project, as a record rather than a word typed into each project. "Palm Hills",
/// "palm hills" and "Palm Hills Developments" used to be three different answers to the same question, which made a
/// developer filter useless and a developer page impossible. One row per company per workspace, and a project points
/// at it.
/// </summary>
public class Developer : ITenantEntity, ISoftDeletable
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Slug { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? Website { get; set; }
    public string? LogoUrl { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public ICollection<Project> Projects { get; set; } = new List<Project>();

    // Soft delete: the row stays, the filter hides it, and nothing that points at it loses its history.
    public DateTimeOffset? DeletedAt { get; set; }
    public Guid? DeletedByUserId { get; set; }
    public string? DeletedReason { get; set; }
}
