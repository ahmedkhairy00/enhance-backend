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

public enum AudienceKind { Users = 0, Leads = 1, Everyone = 2, Custom = 3 }

public enum SectionKind { Hero = 0, FeaturedProperties = 1, Categories = 2, Offering = 3, Stats = 4, Testimonials = 5, Cta = 6, Contact = 7, Projects = 8, RichText = 9, Gallery = 10, Team = 11 }
