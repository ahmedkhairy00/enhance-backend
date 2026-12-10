using Microsoft.AspNetCore.Identity;

namespace Enhance.Api.Domain;

public class AppUser : IdentityUser<Guid>, ITenantEntity, ISoftDeletable
{
    public Guid TenantId { get; set; }
    public string FullName { get; set; } = string.Empty;
    public string? JobTitle { get; set; }
    public string? AvatarUrl { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// The team this person works in, or null when they are on none. One team per person, and the value the whole
    /// team boundary reads: moving somebody is this one column, and every read follows it on the next request.
    /// </summary>
    public Guid? TeamId { get; set; }

    public ICollection<Property> Properties { get; set; } = new List<Property>();
    public ICollection<EmailCampaign> Campaigns { get; set; } = new List<EmailCampaign>();

    // Soft delete: the row stays, the filter hides it, and the admin can put it back.
    public DateTimeOffset? DeletedAt { get; set; }
    public Guid? DeletedByUserId { get; set; }
    public string? DeletedReason { get; set; }
}
