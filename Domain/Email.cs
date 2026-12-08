namespace Enhance.Api.Domain;

public class EmailCampaign : ITenantEntity
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string HtmlBody { get; set; } = string.Empty;
    public string? TextBody { get; set; }
    public AudienceKind Audience { get; set; } = AudienceKind.Everyone;
    public string? CustomRecipients { get; set; }
    public CampaignStatus Status { get; set; } = CampaignStatus.Draft;
    public int TotalCount { get; set; }
    public int SentCount { get; set; }
    public int FailedCount { get; set; }
    public int SkippedCount { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }

    public Guid CreatedByUserId { get; set; }
    public AppUser? CreatedBy { get; set; }

    public ICollection<EmailRecipient> Recipients { get; set; } = new List<EmailRecipient>();
}

public class EmailRecipient : ITenantEntity
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CampaignId { get; set; }
    public EmailCampaign? Campaign { get; set; }
    public string Email { get; set; } = string.Empty;
    public string? Name { get; set; }
    public RecipientStatus Status { get; set; } = RecipientStatus.Pending;
    public string UnsubscribeToken { get; set; } = string.Empty;
    public DateTimeOffset? SentAt { get; set; }
    public string? Error { get; set; }
}

public class EmailSuppression : ITenantEntity
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Email { get; set; } = string.Empty;
    public string? Reason { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
