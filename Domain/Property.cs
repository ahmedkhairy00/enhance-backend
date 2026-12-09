namespace Enhance.Api.Domain;

public class Property : ITenantEntity, ISoftDeletable
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Slug { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public PropertyType Type { get; set; } = PropertyType.Apartment;

    /// <summary>
    /// What kind of unit this is in the market's words: one of <see cref="PropertyCategories"/>, or null on every
    /// unit that existed before the field did. Stored lowercase and hyphenated so a filter and an import agree.
    /// </summary>
    public string? Category { get; set; }
    public ListingStatus Status { get; set; } = ListingStatus.Draft;
    public decimal Price { get; set; }
    public string Currency { get; set; } = "EGP";
    public int Bedrooms { get; set; }
    public int Bathrooms { get; set; }
    public double AreaSqm { get; set; }
    public int? ParkingSpaces { get; set; }
    public int? Floor { get; set; }
    public string City { get; set; } = string.Empty;
    public string District { get; set; } = string.Empty;
    public string? Address { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public bool IsPublished { get; set; } = true;
    public bool IsFeatured { get; set; }

    /// <summary>
    /// In the workspace's VIP set: the units an admin would put in front of a valued customer. Deliberately not
    /// IsFeatured, which decides what the public home page shows; the two answer different questions.
    /// </summary>
    public bool IsVip { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public Guid? ProjectId { get; set; }
    public Project? Project { get; set; }

    /// <summary>
    /// The owner's unit this listing advertises, when it advertises one. Null on every listing that existed before
    /// appointments: those belong to the company, price and all, and nothing about them changes.
    ///
    /// When it is set, <see cref="Price"/> and <see cref="PriceChangedAt"/> are a projection of the owner's asking
    /// price, written only by the price service when the owner moves his number, and refused on every company
    /// endpoint. There is no navigation property on purpose: see the note in <see cref="Data.AppDbContext"/>.
    /// </summary>
    public Guid? UnitId { get; set; }

    /// <summary>When the owner's asking price last moved. The public page shows this date and never a discount badge.</summary>
    public DateTimeOffset? PriceChangedAt { get; set; }

    public Guid? AgentId { get; set; }
    public AppUser? Agent { get; set; }

    public ICollection<PropertyFeature> Features { get; set; } = new List<PropertyFeature>();
    public ICollection<MediaAsset> Media { get; set; } = new List<MediaAsset>();
    public ICollection<Lead> Leads { get; set; } = new List<Lead>();

    // Soft delete: the row stays, the filter hides it, and the admin can put it back.
    public DateTimeOffset? DeletedAt { get; set; }
    public Guid? DeletedByUserId { get; set; }
    public string? DeletedReason { get; set; }
}

public class PropertyFeature : ITenantEntity
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PropertyId { get; set; }
    public Property? Property { get; set; }
    public string Label { get; set; } = string.Empty;
    public int SortOrder { get; set; }
}
