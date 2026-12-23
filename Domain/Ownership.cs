using System.ComponentModel.DataAnnotations.Schema;

namespace Enhance.Api.Domain;

/// <summary>
/// The owner side of the market, and the only tables in this database that carry no TenantId.
///
/// Every row below belongs to a person who owns a flat, not to a company that sells one. That person works with
/// several companies at once, so no single workspace can hold him: an <see cref="AppUser"/> belongs to exactly one
/// tenant, the token that signs him in names that tenant, and <see cref="Data.AppDbContext"/> hides every other
/// tenant's rows from him. An owner who had to be a user of one company could only ever be appointed by that
/// company, and the "works with more than one company" rule could not be written down at all.
///
/// So the owner is a platform principal. His rows are keyed by <c>OwnerAccountId</c> and filtered on it, and the
/// filter fails closed: with no owner context the tables answer nothing, where a tenant table answers everything
/// when the tenant is empty. That difference is the whole safety of this file. A tenant table read with no tenant
/// context widens to every workspace, which is survivable because every request that reaches it has already been
/// pinned to a workspace; an owner table read with no owner context would widen to every owner's price, and the
/// public site is read with no principal at all.
///
/// Nothing here is published by the owner. He sets the number, he is asked before a company is appointed, and the
/// licensed company is the only party that publishes a page.
/// </summary>

public class OwnerAccount : ISoftDeletable
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string FullName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;

    /// <summary>The national ID number as typed on the ownership papers. Personal data: never returned by any list.</summary>
    public string NationalId { get; set; } = string.Empty;

    /// <summary>Unverified until a person at the platform has looked at the deed and the ID.</summary>
    public OwnerVerificationStatus Status { get; set; } = OwnerVerificationStatus.Unverified;
    public DateTimeOffset? SubmittedAt { get; set; }
    public DateTimeOffset? VerifiedAt { get; set; }

    /// <summary>The operator who checked the papers. A workspace admin can never appear here.</summary>
    public Guid? VerifiedByUserId { get; set; }
    public string? VerificationNote { get; set; }

    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// The password, hashed and never read back. It lives on the owner's own row because an owner is not a workspace
    /// user: he belongs to no company, so there is no identity row of ours to hang it on. Every projection of this
    /// record leaves it out, and <see cref="OwnerPasswordChangedAt"/> is what tells a reset from a first sign-in.
    /// </summary>
    public string? PasswordHash { get; set; }
    public DateTimeOffset? PasswordChangedAt { get; set; }

    public ICollection<OwnerUnit> Units { get; set; } = new List<OwnerUnit>();

    public DateTimeOffset? DeletedAt { get; set; }
    public Guid? DeletedByUserId { get; set; }
    public string? DeletedReason { get; set; }
}

/// <summary>
/// One paper in the owner's file. Verification is an evidence question, not a checkbox: a title deed or a developer
/// contract, plus the national ID.
///
/// <para><b>Where these files live, before anyone builds the upload.</b> Not in the listings' media root. That root is
/// served as static files with a week of public cache, which is right for a photograph a visitor is meant to see and
/// wrong for a national ID: once a URL like that is crawled or pasted into a chat it cannot be taken back, and a cache
/// header keeps serving it afterwards. Owner papers belong on their own root outside it, streamed through an
/// authenticated route that decides who may read the file - the way a contract PDF already works, generated on demand
/// and never readable by URL. So the storage service grows a second root and a private serving route; that is the
/// cost, and it is small next to a leaked identity document. Nothing writes <see cref="StorageKey"/> yet, which is
/// exactly why the rule is written here rather than after the fact.</para>
/// </summary>
public class OwnerDocument
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OwnerAccountId { get; set; }
    public OwnerAccount? OwnerAccount { get; set; }

    /// <summary>The unit this paper is about. A deed names one unit; a national ID names none.</summary>
    public Guid? UnitId { get; set; }

    public OwnerDocumentKind Kind { get; set; } = OwnerDocumentKind.TitleDeed;
    /// <summary>
    /// Where the paper is stored - on the owner-paper root, never the listings' media root. See the note on this class:
    /// this key is read through an authenticated route, not turned into a public URL.
    /// </summary>
    public string StorageKey { get; set; } = string.Empty;
    public string OriginalFileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = "application/octet-stream";
    public long SizeBytes { get; set; }

    /// <summary>The number printed on the paper, as the owner typed it, so a reviewer can match it to the scan.</summary>
    public string? Reference { get; set; }

    public OwnerDocumentStatus Status { get; set; } = OwnerDocumentStatus.Submitted;
    public DateTimeOffset UploadedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid? ReviewedByUserId { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public string? ReviewNote { get; set; }
}

/// <summary>
/// The unit itself: the physical flat, not an advert for it. This is the dedup key the whole market turns on. One
/// row per flat, whoever advertises it, so the platform can answer "who holds this unit" and "how many companies
/// are advertising it" instead of counting the same flat three times because three brokers typed it three times.
///
/// It carries the owner's asking price and nothing about how the flat is presented: the copy, the photographs and
/// the salesperson belong to the company that publishes, and live on the tenant side as a listing
/// (<see cref="Property"/> with a <c>UnitId</c>).
/// </summary>
public class OwnerUnit : ISoftDeletable
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OwnerAccountId { get; set; }
    public OwnerAccount? OwnerAccount { get; set; }

    // The identity a unit is deduplicated on. Either a project, a building and a unit number, or an address and an
    // area; the key is built from whichever of the two the owner supplied, see OwnershipRules.UnitKey.
    public string? ProjectName { get; set; }
    public string? Building { get; set; }
    public string? UnitNumber { get; set; }
    public string? Address { get; set; }
    public string City { get; set; } = string.Empty;
    public string? District { get; set; }

    /// <summary>Built once, on registration, and never rebuilt: it is the unique index that stops a second owner claiming the same flat.</summary>
    public string DedupKey { get; set; } = string.Empty;
    public UnitIdentitySource IdentitySource { get; set; } = UnitIdentitySource.UnitNumber;

    public double AreaSqm { get; set; }
    public int? Floor { get; set; }
    public int? Bedrooms { get; set; }
    public int? Bathrooms { get; set; }
    public PropertyType Type { get; set; } = PropertyType.Apartment;

    /// <summary>The owner's number. Written only by the owner, through a dated price event, never by a company.</summary>
    public decimal AskingPrice { get; set; }
    public string Currency { get; set; } = "EGP";

    /// <summary>When the asking price last moved. The public page shows this date and never a discount badge.</summary>
    public DateTimeOffset PriceChangedAt { get; set; } = DateTimeOffset.UtcNow;

    public UnitVerificationStatus Status { get; set; } = UnitVerificationStatus.Unverified;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public ICollection<UnitPriceEvent> PriceEvents { get; set; } = new List<UnitPriceEvent>();

    public DateTimeOffset? DeletedAt { get; set; }
    public Guid? DeletedByUserId { get; set; }
    public string? DeletedReason { get; set; }
}

/// <summary>
/// One move of the owner's number, dated, append-only. This is the record the market research says exists everywhere
/// and nowhere else: a price change is an event, not a field that quietly becomes something else. The unit's
/// <see cref="OwnerUnit.AskingPrice"/> is the projection of the newest row here, so the history can never disagree with
/// the current number, and nothing can edit a price that was already announced.
/// </summary>
public class UnitPriceEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UnitId { get; set; }
    public Guid OwnerAccountId { get; set; }

    public decimal Price { get; set; }
    public string Currency { get; set; } = "EGP";

    /// <summary>Who moved it. The owner sets a price; a broker can only ask, and an accepted ask is recorded as such.</summary>
    public PriceEventSource Source { get; set; } = PriceEventSource.OwnerSet;
    public Guid? PriceChangeRequestId { get; set; }
    public Guid? RecordedByOwnerAccountId { get; set; }
    public string? Note { get; set; }

    public DateTimeOffset RecordedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// A broker asking the owner to move his number. The broker may request and may not make: accepting this row is what
/// writes a <see cref="UnitPriceEvent"/>, and until the owner accepts there is no new price anywhere.
/// </summary>
public class UnitPriceChangeRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UnitId { get; set; }
    public Guid OwnerAccountId { get; set; }
    public Guid RequestedByTenantId { get; set; }
    public Guid RequestedByUserId { get; set; }

    public decimal ProposedPrice { get; set; }
    public string? Note { get; set; }
    public PriceChangeRequestStatus Status { get; set; } = PriceChangeRequestStatus.Pending;
    public DateTimeOffset RequestedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? DecidedAt { get; set; }
    public Guid? DecidedByOwnerAccountId { get; set; }
    public string? DecisionNote { get; set; }
}

/// <summary>
/// The private offer: a percentage off the owner's asking price, for one named buyer, for seven or fourteen days.
/// It is a negotiation instrument and never a price. It does not touch <see cref="OwnerUnit.AskingPrice"/>, it does not
/// write a <see cref="UnitPriceEvent"/>, and no company may publish it: the public page shows the asking price and
/// the date it last moved, and a buyer who was quoted less than that was quoted less than that by one broker.
/// </summary>
public class UnitDiscountOffer
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UnitId { get; set; }
    public Guid OwnerAccountId { get; set; }

    /// <summary>What the owner typed. A share of the asking price, not a new price.</summary>
    public decimal Percentage { get; set; }

    /// <summary>
    /// The asking price at the moment the offer was written, frozen. Never the last published price: a company that
    /// published a stale number must not be able to turn its own staleness into a bigger cut.
    /// </summary>
    public decimal ReferencePrice { get; set; }
    public string Currency { get; set; } = "EGP";

    /// <summary>
    /// The buyer this offer is for, and the only thing that makes it an offer at all.
    ///
    /// There is no audience column and no way to write one, and that is the point. An offer is one buyer, through the
    /// broker who registered them: a negotiation. A percentage that any appointed broker may quote to any buyer is not
    /// a negotiation, it is a price cut that never reaches the price history, and the page that shows the asking price
    /// and the date it last moved would be telling a buyer something untrue. If the owner wants to reach more than one
    /// buyer, that is a price event with a date on it, and the page shows it.
    /// </summary>
    public Guid UnitEnquiryId { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Exactly seven or fourteen days after <see cref="CreatedAt"/>; nothing else is offered.</summary>
    public DateTimeOffset ExpiresAt { get; set; }
    public DiscountOfferStatus Status { get; set; } = DiscountOfferStatus.Active;
    public DateTimeOffset? WithdrawnAt { get; set; }

    /// <summary>What a broker may quote: the reference price less the percentage. Computed, never stored.</summary>
    [NotMapped]
    public decimal OfferedPrice => Math.Round(ReferencePrice * (1 - Percentage / 100m), 2);
}

/// <summary>
/// The owner's photograph of his own flat, stored for him and readable by the brokers he is talking to. It is not the
/// company's gallery: the licensed company publishes its own photographs, and the two are deliberately separate so
/// neither side can be blamed for the other's picture.
/// </summary>
public class UnitPhoto
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UnitId { get; set; }
    public Guid OwnerAccountId { get; set; }

    public string StorageKey { get; set; } = string.Empty;
    public string OriginalFileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = "image/webp";
    public long SizeBytes { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public string? Lqip { get; set; }
    public int SortOrder { get; set; }
    public bool IsCover { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// The appointment: the permission a company holds on a unit. It is the object the market research describes and
/// the existing model has no place for. A company does not own a copy of the unit; it holds a dated appointment to
/// it, exclusive or shared, at a commission, and only while the owner has approved it.
///
/// It lives on the platform side because it is the join between the two realms and because it must be answerable
/// across companies: exclusivity is meaningless if each company's copy of the appointment is hidden from the others.
/// It carries a copy of both sides' keys (<c>OwnerAccountId</c> and <c>CompanyTenantId</c>) so one query filter can
/// show it to the owner and to the company and to nobody else.
/// </summary>
public class UnitAppointment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UnitId { get; set; }

    /// <summary>Denormalised from the unit at creation and never changed: an appointment cannot move to another owner's flat.</summary>
    public Guid OwnerAccountId { get; set; }

    public Guid CompanyTenantId { get; set; }
    public Guid BrokerUserId { get; set; }

    public AppointmentMode Mode { get; set; } = AppointmentMode.Shared;
    public DateOnly StartDate { get; set; }

    /// <summary>The last day the appointment covers. The clock reads this, not the status column, so a stale row cannot keep a page up.</summary>
    public DateOnly EndDate { get; set; }

    public decimal CommissionPercent { get; set; }

    /// <summary>
    /// The share of the commission owed to the company that registered the buyer first, when this company did not.
    /// Set on the appointment, so the split is a term of the appointment rather than something agreed in a chat.
    /// </summary>
    public decimal LeadSplitPercent { get; set; }

    public AppointmentStatus Status { get; set; } = AppointmentStatus.AwaitingOwnerApproval;

    /// <summary>The projection of the approval decision, so the common question is one column and not a join.</summary>
    public Guid? ApprovedByOwnerAccountId { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }

    public Guid CreatedByUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? EndedAt { get; set; }
}

/// <summary>
/// Every decision taken on an appointment, append-only: who, when, and from where. "From where" is not decoration.
/// The owner approving a broker is the consent the whole model rests on, and consent that cannot be attributed to an
/// address is not evidence.
/// </summary>
public class AppointmentDecision
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AppointmentId { get; set; }
    public UnitAppointment? Appointment { get; set; }

    public Guid UnitId { get; set; }
    public Guid OwnerAccountId { get; set; }
    public Guid CompanyTenantId { get; set; }

    public AppointmentDecisionKind Kind { get; set; } = AppointmentDecisionKind.Approved;
    public AppointmentActor Actor { get; set; } = AppointmentActor.Owner;

    /// <summary>Exactly one of these is set, matching <see cref="Actor"/>.</summary>
    public Guid? ActorOwnerAccountId { get; set; }
    public Guid? ActorTenantId { get; set; }
    public Guid? ActorUserId { get; set; }

    public string? IpAddress { get; set; }
    public string? UserAgent { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset DecidedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// A registered enquiry about a unit, and the answer to "whose buyer is this". The first enquiry for one buyer on one
/// unit wins, across every company: two brokers cannot both be paid for the same person walking into the same flat.
///
/// The stamp is keyed on the buyer, not on the unit alone. One flat has many buyers, and a unit-level stamp would hand
/// the second company's customer to the first company because somebody else enquired last month. The buyer key is the
/// phone number or the email, folded the same way the unit key is folded, so <c>+20 100 000 0000</c> and
/// <c>00201000000000</c> are one buyer.
/// </summary>
public class UnitEnquiry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UnitId { get; set; }
    public Guid OwnerAccountId { get; set; }

    /// <summary>The company that registered this enquiry. Every enquiry is registered by somebody, never by the platform.</summary>
    public Guid CompanyTenantId { get; set; }
    public Guid? AppointmentId { get; set; }

    public string BuyerName { get; set; } = string.Empty;
    public string? BuyerPhone { get; set; }
    public string? BuyerEmail { get; set; }

    /// <summary>The folded phone or email that identifies the buyer, and the column "first wins" is decided on.</summary>
    public string BuyerKey { get; set; } = string.Empty;

    /// <summary>True on exactly one row per (unit, buyer): the first enquiry, which owns the lead.</summary>
    public bool IsFirstForBuyer { get; set; }

    /// <summary>The company that owns the lead, which is this row's company when <see cref="IsFirstForBuyer"/> is true.</summary>
    public Guid LeadOwnerTenantId { get; set; }

    public DateTimeOffset RegisteredAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// One attempt to get back into an owner's account. The same rules as the workspace reset: the raw token exists only in
/// the mail, the row keeps its hash, it works once, and it is consumed only when the password actually changes.
///
/// It is its own table rather than a row in <c>PasswordResetTokens</c> because that one is scoped to a workspace and an
/// owner has none: reusing it would mean a nullable tenant on a table whose whole purpose is to be tenant-scoped.
/// </summary>
public class OwnerPasswordResetToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OwnerAccountId { get; set; }
    public string TokenHash { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
    public DateTimeOffset? SupersededAt { get; set; }
    public string? Language { get; set; }
}
