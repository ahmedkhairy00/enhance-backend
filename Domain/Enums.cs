namespace Enhance.Api.Domain;

public enum PropertyType { Apartment = 1, Villa = 2, Penthouse = 3, Townhouse = 4, Duplex = 5, Office = 6, Chalet = 7 }

public enum ListingStatus { Draft = 0, Available = 1, Reserved = 2, Sold = 3, OffPlan = 4 }

public enum ProjectStatus { ComingSoon = 0, Selling = 1, Completed = 2 }

public enum MediaKind { Image = 1, Video = 2 }

public enum MediaStatus { Pending = 0, Processing = 1, Ready = 2, Failed = 3 }

public enum LeadStatus { New = 0, Contacted = 1, Qualified = 2, Closed = 3, Spam = 4 }

/// <summary>Requested means the customer booked and nobody has confirmed yet.</summary>
public enum ViewingStatus { Requested = 0, Confirmed = 1, Completed = 2, Cancelled = 3, NoShow = 4 }

public enum CampaignStatus { Draft = 0, Queued = 1, Sending = 2, Sent = 3, PartiallyFailed = 4, Failed = 5 }

public enum RecipientStatus { Pending = 0, Sent = 1, Failed = 2, Skipped = 3 }

/// <summary>Who a campaign goes to. <see cref="Role"/> sends to everyone in the workspace holding one role, which
/// is what a brokerage means by "the brokers" or "the sales team".</summary>
public enum AudienceKind { Users = 0, Leads = 1, Everyone = 2, Custom = 3, Role = 4, Vip = 5 }

/// <summary>
/// The layout a block on a page draws. <c>Showcase</c> is a full-bleed picture with its words on it, and
/// <c>Pinned</c> is a building held still while lines scroll past it: the two layouts the platform's own page
/// draws. A page with no layout for a kind shows that block's words plainly rather than dropping it.
/// </summary>
public enum SectionKind { Hero = 0, FeaturedProperties = 1, Categories = 2, Offering = 3, Stats = 4, Testimonials = 5, Cta = 6, Contact = 7, Projects = 8, RichText = 9, Gallery = 10, Team = 11, Showcase = 12, Pinned = 13 }

/// <summary>A sale transfers the unit; a rent hands it over for a term.</summary>
/// <summary>
/// The kinds of contract the product carries. A commercial lease is its own form rather than a rent with different
/// words: it runs under a different tenancy law, its deposit and its renewal read differently, and the workspace
/// writes it separately. A shop sold outright is a <see cref="Sale"/>; a shop let for a term is <see cref="Commercial"/>.
/// </summary>
public enum ContractType { Sale = 1, Rent = 2, Commercial = 3 }

/// <summary>Draft while it is being written, Issued when it goes to the parties, Signed when they signed, Cancelled when it is void.</summary>
public enum ContractStatus { Draft = 0, Issued = 1, Signed = 2, Cancelled = 3 }

// The owner side of the market. See Domain/Ownership.cs for why these tables carry no TenantId.

/// <summary>An owner is usable only once a person at the platform has seen his deed and his ID.</summary>
public enum OwnerVerificationStatus { Unverified = 0, PendingReview = 1, Verified = 2, Rejected = 3 }

public enum OwnerDocumentKind { TitleDeed = 0, DeveloperContract = 1, NationalId = 2 }

public enum OwnerDocumentStatus { Submitted = 0, Accepted = 1, Rejected = 2 }

/// <summary>Which half of the identity rule produced the unit's dedup key: project/building/number, or address/area.</summary>
public enum UnitIdentitySource { UnitNumber = 0, Address = 1 }

public enum UnitVerificationStatus { Unverified = 0, PendingReview = 1, Verified = 2, Rejected = 3 }

/// <summary>OwnerSet is the owner moving his own number; BrokerRequestAccepted is the same move after a broker asked for it.</summary>
public enum PriceEventSource { OwnerSet = 0, BrokerRequestAccepted = 1 }

public enum PriceChangeRequestStatus { Pending = 0, Accepted = 1, Declined = 2, Withdrawn = 3 }

public enum DiscountOfferStatus { Active = 0, Expired = 1, Withdrawn = 2 }

/// <summary>Exclusive means no other company may hold a live appointment on the unit at the same time.</summary>
public enum AppointmentMode { Exclusive = 0, Shared = 1 }

public enum AppointmentStatus { AwaitingOwnerApproval = 0, Active = 1, Declined = 2, Expired = 3, Withdrawn = 4 }

/// <summary>Where an appointment sits against its clock, which is a fact about time and not about the status column.</summary>
public enum AppointmentPhase { NotStarted = 0, Running = 1, Nudging = 2, Lapsed = 3 }

public enum AppointmentDecisionKind { Approved = 0, Declined = 1, Withdrawn = 2 }

/// <summary>Who took the decision. A company may withdraw its own appointment; only the owner may approve one.</summary>
public enum AppointmentActor { Owner = 0, Company = 1 }
