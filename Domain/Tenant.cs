using System.ComponentModel.DataAnnotations.Schema;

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

    /// <summary>
    /// The company's own mark, as its public page shows it. Null on every workspace that has not uploaded one, and a
    /// null here means the page falls back to the platform mark rather than showing a broken image.
    /// </summary>
    public string? LogoUrl { get; set; }

    /// <summary>
    /// The company's own published details: the number a customer calls, the address they write to and where the desk
    /// is. All three are the company's to publish, so the public page shows whichever are filled and omits the rest.
    /// </summary>
    public string? PublicPhone { get; set; }
    public string? PublicEmail { get; set; }
    public string? PublicAddress { get; set; }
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

    // The licence that makes this company a licensed broker, which is what an owner is being asked to trust when he
    // approves an appointment. Empty on every workspace that existed before appointments: the appointment rule
    // refuses an unlicensed company, and the publish rule does not look here at all, so nothing that worked before
    // this column is switched off by it.
    public string? LicenceNumber { get; set; }
    public string? LicenceAuthority { get; set; }
    public DateTimeOffset? LicenceVerifiedAt { get; set; }
    public Guid? LicenceVerifiedByUserId { get; set; }
    public string? LicenceVerifiedNote { get; set; }

    /// <summary>Whether an owner may appoint this company. Nothing else reads it.</summary>
    [NotMapped]
    public bool IsLicensed => LicenceVerifiedAt is not null;
}
