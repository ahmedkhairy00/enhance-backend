namespace Enhance.Api.Domain;

public class EmailCampaign : ITenantEntity
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string HtmlBody { get; set; } = string.Empty;
    public string? TextBody { get; set; }

    /// <summary>
    /// The line an inbox shows beside the subject. It is the first thing a reader sees after the subject, so it is
    /// kept as its own field rather than folded into the body where a composer could not show it back.
    /// </summary>
    public string? Preheader { get; set; }

    /// <summary>
    /// The composed body as blocks (see <c>Features/Email/CampaignBlocks.cs</c>). Null means the campaign is written
    /// as raw HTML in <see cref="HtmlBody"/>, which is what every campaign created before the composer was.
    /// </summary>
    public string? BlocksJson { get; set; }
    public AudienceKind Audience { get; set; } = AudienceKind.Everyone;

    /// <summary>The role an <see cref="AudienceKind.Role"/> campaign goes to: Admin, Manager, Sales, Editor or Customer.</summary>
    public string? AudienceRole { get; set; }

    public string? CustomRecipients { get; set; }
    public CampaignStatus Status { get; set; } = CampaignStatus.Draft;
    public int TotalCount { get; set; }
    public int SentCount { get; set; }
    public int FailedCount { get; set; }
    public int SkippedCount { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>
    /// Why a campaign ended the way it did, in a line a person can read: the teams it was addressed to that no longer
    /// exist, and whether anything was sent. Null when there is nothing to explain.
    /// </summary>
    public string? StatusReason { get; set; }

    public Guid CreatedByUserId { get; set; }
    public AppUser? CreatedBy { get; set; }

    /// <summary>
    /// The single team a campaign was composed for, recorded when it was queued, before a campaign could name more
    /// than one. A manager's campaign reached that team's customers and nobody else's; an admin's carried no team and
    /// reached the workspace, which is what a campaign always did.
    ///
    /// <para>Nothing writes this any more: a send records its target in <see cref="AudienceTeamIds"/>. It is kept and
    /// still read so a campaign queued before the target could name teams keeps reaching the team it was composed
    /// for.</para>
    /// </summary>
    public Guid? TeamId { get; set; }

    /// <summary>
    /// The teams this campaign is addressed to, comma separated, empty or null for the whole workspace. It holds a
    /// target, not a list of people: who is on a team is read from the person when the send builds the list, so
    /// somebody who joins a team before the send is included and somebody who leaves it is not.
    ///
    /// <para>Stored rather than worked out at send time because the send runs in the background, where there is no
    /// caller to ask.</para>
    /// </summary>
    public string? AudienceTeamIds { get; set; }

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
