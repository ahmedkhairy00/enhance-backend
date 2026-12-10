namespace Enhance.Api.Domain;

/// <summary>
/// A team inside a workspace: one manager and the sellers and brokers under them. It is the unit the workspace works
/// in, and the thing a person's visibility is read from - a broker sees their own book, a manager sees their team's,
/// and an admin sees everything.
///
/// Membership is not stored here. It is <see cref="AppUser.TeamId"/> on the person, one team each, so moving somebody
/// from one team to another is a single column change and every read follows it on the next request. A team's manager
/// is named on the team itself, and a person manages at most one team.
/// </summary>
public class Team : ITenantEntity, ISoftDeletable
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = string.Empty;

    /// <summary>The one person who manages this team. Null until an admin assigns one.</summary>
    public Guid? ManagerUserId { get; set; }
    public AppUser? Manager { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? DeletedAt { get; set; }
    public Guid? DeletedByUserId { get; set; }
    public string? DeletedReason { get; set; }
}
