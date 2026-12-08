namespace Enhance.Api.Domain;

public enum SubscriptionStatus { Trialing = 0, Active = 1, PastDue = 2, Canceled = 3 }

/// <summary>A plan is platform level: it is sold to tenants, so it carries no TenantId.</summary>
public class Plan
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public decimal PriceEgp { get; set; }
    public decimal PriceUsd { get; set; }
    public int IntervalMonths { get; set; } = 1;
    public int MaxProperties { get; set; }
    public int MaxProjects { get; set; }
    public int MaxUsers { get; set; }
    public int MaxStorageMb { get; set; }
    public int MaxLanguages { get; set; }
    public bool AllowsCampaigns { get; set; }
    public bool AllowsCustomDomain { get; set; }
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;

    public ICollection<PlanFeature> Features { get; set; } = new List<PlanFeature>();
    public ICollection<Subscription> Subscriptions { get; set; } = new List<Subscription>();
}

public class PlanFeature
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PlanId { get; set; }
    public Plan? Plan { get; set; }
    public string Label { get; set; } = string.Empty;
    public bool IsIncluded { get; set; } = true;
    public int SortOrder { get; set; }
}

/// <summary>One subscription per tenant. The tenant key keeps it inside the same isolation as every other table.</summary>
public class Subscription : ITenantEntity
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PlanId { get; set; }
    public Plan? Plan { get; set; }
    public SubscriptionStatus Status { get; set; } = SubscriptionStatus.Trialing;
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? TrialEndsAt { get; set; }
    public DateTimeOffset CurrentPeriodStart { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset CurrentPeriodEnd { get; set; } = DateTimeOffset.UtcNow.AddMonths(1);
    public DateTimeOffset? CanceledAt { get; set; }
    public string Currency { get; set; } = "EGP";
    public decimal Amount { get; set; }
    public string? ExternalReference { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
