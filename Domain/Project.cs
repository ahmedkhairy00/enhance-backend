namespace Enhance.Api.Domain;

public class Project : ITenantEntity
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Slug { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string City { get; set; } = string.Empty;
    public string District { get; set; } = string.Empty;
    public string? Developer { get; set; }
    public DateOnly? CompletionDate { get; set; }
    public ProjectStatus Status { get; set; } = ProjectStatus.Selling;
    public bool IsPublished { get; set; } = true;
    public bool IsFeatured { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    // The salesperson who owns this development. An enquiry on one of its units goes to them first.
    public Guid? OwnerId { get; set; }
    public AppUser? Owner { get; set; }

    public ICollection<Property> Properties { get; set; } = new List<Property>();
    public ICollection<MediaAsset> Media { get; set; } = new List<MediaAsset>();
}
