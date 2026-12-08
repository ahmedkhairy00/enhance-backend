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

    public ICollection<Property> Properties { get; set; } = new List<Property>();
    public ICollection<EmailCampaign> Campaigns { get; set; } = new List<EmailCampaign>();

    // Soft delete: the row stays, the filter hides it, and the admin can put it back.
    public DateTimeOffset? DeletedAt { get; set; }
    public Guid? DeletedByUserId { get; set; }
    public string? DeletedReason { get; set; }
}
