namespace Enhance.Api.Domain;

public class Lead : ITenantEntity, ISoftDeletable
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public string? Message { get; set; }
    public string? Source { get; set; }
    public LeadStatus Status { get; set; } = LeadStatus.New;

    /// <summary>
    /// Marked by an admin as a customer worth the best of the catalogue. A mark a person sets, not something the
    /// system infers: nothing in an enquiry yet says who is a VIP, and a guess would mail the wrong people.
    /// </summary>
    public bool IsVip { get; set; }
    public DateTimeOffset? VipSince { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ContactedAt { get; set; }

    public Guid? PropertyId { get; set; }
    public Property? Property { get; set; }

    public Guid? ProjectId { get; set; }
    public Project? Project { get; set; }

    // What the site assistant gathered: budget, preferences, the unit discussed, and the transcript.
    public string? AssistantContextJson { get; set; }

    // Routing: who owns the enquiry and what happens next.
    public Guid? OwnerId { get; set; }
    public AppUser? Owner { get; set; }
    public DateTimeOffset? AssignedAt { get; set; }
    public string? RoutingReason { get; set; }
    public string? NextStep { get; set; }
    public DateTimeOffset? NextStepDueAt { get; set; }
    public DateTimeOffset? LastFollowUpAt { get; set; }
    public int FollowUpCount { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }

    // Soft delete: the row stays, the filter hides it, and the admin can put it back.
    public DateTimeOffset? DeletedAt { get; set; }
    public Guid? DeletedByUserId { get; set; }
    public string? DeletedReason { get; set; }
}
