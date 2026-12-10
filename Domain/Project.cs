namespace Enhance.Api.Domain;

public class Project : ITenantEntity, ISoftDeletable
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Slug { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string City { get; set; } = string.Empty;
    public string District { get; set; } = string.Empty;
    public string? Developer { get; set; }

    /// <summary>
    /// The developer as a record. <see cref="Developer"/> above is the free text projects carried before there was a
    /// record; it is kept so nothing that reads it breaks, and a project saved with a record fills it with the record's
    /// name so an older reader still shows a name.
    /// </summary>
    public Guid? DeveloperId { get; set; }
    public Developer? DeveloperCompany { get; set; }
    public DateOnly? CompletionDate { get; set; }
    public ProjectStatus Status { get; set; } = ProjectStatus.Selling;
    public bool IsPublished { get; set; } = true;
    public bool IsFeatured { get; set; }

    /// <summary>In the workspace's VIP set: a project an admin would put in front of a valued customer.</summary>
    public bool IsVip { get; set; }
    // Where the project sits. Optional: the map falls back to the district centre when it is empty.
    public double? Latitude { get; set; }
    // A photograph for the project itself. The listing and the home rail show this when the project has no
    // cover in its media collection, so a project can have a picture without a full gallery.
    public string? ImageUrl { get; set; }
    public double? Longitude { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    // The approval a project must hold before it may be advertised in Egypt: the decree or city-agency
    // statement, and who issued it. Empty means the project cannot be advertised, and the admin says why.
    public string? ApprovalReference { get; set; }
    public string? ApprovalAuthority { get; set; }

    // The salesperson who owns this development. An enquiry on one of its units goes to them first.
    public Guid? OwnerId { get; set; }
    public AppUser? Owner { get; set; }

    public ICollection<Property> Properties { get; set; } = new List<Property>();
    public ICollection<MediaAsset> Media { get; set; } = new List<MediaAsset>();

    // Soft delete: the row stays, the filter hides it, and the admin can put it back.
    public DateTimeOffset? DeletedAt { get; set; }
    public Guid? DeletedByUserId { get; set; }
    public string? DeletedReason { get; set; }
}
