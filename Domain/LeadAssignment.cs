namespace Enhance.Api.Domain;

/// <summary>
/// One move of an enquiry: who it left, who it went to, and who did it.
///
/// <para>The board already says who owns an enquiry now. This is the record of how it got there, because "who moved
/// it" is a question a manager asks when an enquiry lands on the wrong desk, and an owner column that only carries
/// the latest name cannot answer it. A move to the unassigned pool is a move like any other, so a row is written for
/// it too: an enquiry that quietly lost its owner is exactly the thing this table exists to make visible.</para>
///
/// <para><see cref="ByUserName"/> is a snapshot, not a join. The person who moved it can be removed from the
/// workspace afterwards, and the record of the move has to survive that: a history row that reads "moved by
/// (unknown)" is worse than no history at all.</para>
/// </summary>
public class LeadAssignment : ITenantEntity
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid LeadId { get; set; }
    public Lead? Lead { get; set; }

    /// <summary>The owner it left, or null when nobody had it.</summary>
    public Guid? FromOwnerId { get; set; }

    /// <summary>
    /// The owner it left, named as they read at the time. A snapshot for the same reason as
    /// <see cref="ByUserName"/>: the console tells an admin that switching a person off keeps their name on every
    /// enquiry they touched, and a handover is exactly the moment that promise is kept or broken. An id alone would
    /// print nothing once the account is off the screen.
    /// </summary>
    public string? FromOwnerName { get; set; }

    /// <summary>The owner it went to, or null when it was put back in the unassigned pool.</summary>
    public Guid? ToOwnerId { get; set; }

    /// <summary>The signed-in person who made the move.</summary>
    public Guid? ByUserId { get; set; }

    /// <summary>Their name as it read at the time. Kept so the row still answers after the account is gone.</summary>
    public string ByUserName { get; set; } = string.Empty;

    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>The rule that decided it, or "Reassigned by hand". Same vocabulary as <see cref="Lead.RoutingReason"/>.</summary>
    public string Reason { get; set; } = string.Empty;
}
