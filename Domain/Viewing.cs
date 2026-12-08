namespace Enhance.Api.Domain;

/// <summary>
/// A real viewing appointment: a customer, a property and a time that lands on a salesperson's calendar.
/// A lead records what the person wants; a viewing records when somebody will show them the property.
/// </summary>
public class Viewing : ITenantEntity
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid PropertyId { get; set; }
    public Property? Property { get; set; }

    public Guid? LeadId { get; set; }
    public Lead? Lead { get; set; }

    public string Name { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public string? Notes { get; set; }

    /// <summary>Start of the appointment in UTC. The tenant's working hours decide which starts are offered.</summary>
    public DateTimeOffset StartsAt { get; set; }
    public int DurationMinutes { get; set; } = 60;

    public ViewingStatus Status { get; set; } = ViewingStatus.Requested;

    /// <summary>The salesperson whose calendar this appointment sits on. Null means the manager still has to assign it.</summary>
    public Guid? OwnerId { get; set; }
    public AppUser? Owner { get; set; }

    public string? StatusReason { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? DecidedAt { get; set; }
}
