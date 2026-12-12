using Enhance.Api.Domain;

namespace Enhance.Api.Features.Properties;

public sealed record PropertySummaryDto(
    Guid Id,
    string Slug,
    string Title,
    string? Excerpt,
    string Type,
    string Status,
    decimal Price,
    string Currency,
    int Bedrooms,
    int Bathrooms,
    double AreaSqm,
    string City,
    string District,
    bool IsFeatured,
    string? CoverUrl,
    string? CoverLqip,
    string? ProjectName,
    int MediaCount,
    string? Category = null);

/// The admin list carries two facts the public summary deliberately does not: whether a unit is published, and the
/// project id, so the back office can filter by project instead of matching on a name that can repeat.
public sealed record PropertyAdminSummaryDto(
    Guid Id,
    string Slug,
    string Title,
    string? Excerpt,
    string Type,
    string Status,
    decimal Price,
    string Currency,
    int Bedrooms,
    int Bathrooms,
    double AreaSqm,
    string City,
    string District,
    bool IsFeatured,
    string? CoverUrl,
    string? CoverLqip,
    string? ProjectName,
    int MediaCount,
    Guid? ProjectId,
    bool IsPublished,
    bool IsVip,
    string? Category = null);

public sealed record PropertyDetailDto(
    Guid Id,
    string Slug,
    string Title,
    string? Description,
    string Type,
    string Status,
    decimal Price,
    string Currency,
    int Bedrooms,
    int Bathrooms,
    double AreaSqm,
    int? ParkingSpaces,
    int? Floor,
    string City,
    string District,
    string? Address,
    double? Latitude,
    double? Longitude,
    bool IsPublished,
    bool IsFeatured,
    Guid? ProjectId,
    string? ProjectName,
    string? ProjectSlug,
    Guid? AgentId,
    string? AgentName,
    string[] Features,
    IReadOnlyList<Features.Media.MediaDto> Media,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    bool IsVip,
    string? Category = null);

/// <summary>One tick in the list: whether this unit belongs in the workspace's VIP set.</summary>
public sealed record PropertyVipRequest(bool IsVip);

public sealed record PropertyUpsertRequest(
    string Title,
    string? Description,
    string? Type,
    string? Status,
    decimal Price,
    string? Currency,
    int Bedrooms,
    int Bathrooms,
    double AreaSqm,
    int? ParkingSpaces,
    int? Floor,
    string City,
    string District,
    string? Address,
    double? Latitude,
    double? Longitude,
    Guid? ProjectId,
    Guid? AgentId,
    bool IsPublished,
    bool IsFeatured,
    string[]? Features,
    string? Slug,
    string? Category = null,
    // The owner's unit this listing advertises, when it advertises one. Null on every listing that predates the owner
    // side, and the listing behaves exactly as it did before when it is null.
    Guid? UnitId = null);

public sealed record PropertyFilters(
    string? Q,
    string? Type,
    string? Status,
    string? City,
    decimal? MinPrice,
    decimal? MaxPrice,
    int? Beds,
    bool? Featured,
    string? Sort,
    int Page,
    int PageSize,
    string? Lang);
