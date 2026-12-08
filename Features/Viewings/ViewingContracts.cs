using Enhance.Api.Domain;

namespace Enhance.Api.Features.Viewings;

public sealed record ViewingRequest(Guid PropertyId, string Name, string Email, string? Phone, DateTimeOffset StartsAt, string? Notes, string? Company = null);

public sealed record ViewingSlotDto(DateTimeOffset StartsAt, string LocalTime, bool Available);

public sealed record AvailabilityDto(string TimeZone, int SlotMinutes, IReadOnlyList<ViewingSlotDto> Slots);

public sealed record ViewingDto(Guid Id, Guid PropertyId, string PropertyTitle, string? PropertySlug, string Name, string Email,
    string? Phone, string? Notes, DateTimeOffset StartsAt, DateTimeOffset EndsAt, int DurationMinutes, string Status,
    Guid? OwnerId, string? OwnerName, string? StatusReason, DateTimeOffset CreatedAt, Guid? LeadId);

public sealed record ViewingStatusRequest(string Status, string? Reason);

public sealed record ViewingOwnerRequest(Guid OwnerId);

public static class ViewingMapping
{
    public static ViewingDto ToDto(this Viewing viewing) => new(
        viewing.Id,
        viewing.PropertyId,
        viewing.Property?.Title ?? string.Empty,
        viewing.Property?.Slug,
        viewing.Name,
        viewing.Email,
        viewing.Phone,
        viewing.Notes,
        viewing.StartsAt,
        viewing.StartsAt.AddMinutes(viewing.DurationMinutes),
        viewing.DurationMinutes,
        viewing.Status.ToString().ToLowerInvariant(),
        viewing.OwnerId,
        viewing.Owner?.FullName,
        viewing.StatusReason,
        viewing.CreatedAt,
        viewing.LeadId);
}
