namespace Enhance.Api.Domain;

public interface ITenantEntity
{
    Guid TenantId { get; set; }
}

public class Tenant
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Slug { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? PrimaryDomain { get; set; }
    public string? ConnectionString { get; set; }
    public string Plan { get; set; } = "standard";
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Set when the operator removes the workspace from the platform. The row and everything in it stay: the slug
    /// stops resolving, sign-in is refused and the console lists it as deleted. It is the only kind of removal this
    /// application has, and it is undone by clearing this field (the restore route), not by putting data back.
    /// </summary>
    public DateTimeOffset? DeletedAt { get; set; }

    /// <summary>Who removed it, so the console can say so rather than only that it is gone.</summary>
    public Guid? DeletedByUserId { get; set; }
}
