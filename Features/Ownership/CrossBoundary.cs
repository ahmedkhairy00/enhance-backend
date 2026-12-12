using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Enhance.Api.Infrastructure.Configuration;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Ownership;

/// <summary>
/// What a company is allowed to see of an owner's flat. A projection and not the entity, because the entity carries
/// the owner's account and the owner's file, and a broker looking at a unit he is appointed to needs the flat and the
/// number and nothing else.
/// </summary>
public sealed record UnitView(
    Guid Id,
    string? ProjectName,
    string? Building,
    string? UnitNumber,
    string? Address,
    string City,
    string? District,
    double AreaSqm,
    int? Floor,
    int? Bedrooms,
    int? Bathrooms,
    PropertyType Type,
    decimal AskingPrice,
    string Currency,
    DateTimeOffset PriceChangedAt,
    UnitVerificationStatus Status,
    Guid AppointmentId,
    DateOnly AppointmentEndsOn);

/// <summary>
/// A discount as the broker it was written for sees it: the buyer it names, the percentage, what that percentage was
/// taken from, and when it stops. There is no audience field because an offer has exactly one audience, the buyer in
/// <paramref name="UnitEnquiryId"/>.
/// </summary>
public sealed record OfferView(
    Guid Id,
    Guid UnitId,
    Guid UnitEnquiryId,
    decimal Percentage,
    decimal ReferencePrice,
    decimal OfferedPrice,
    string Currency,
    DateTimeOffset ExpiresAt);

/// <summary>What the evening sweep did, so the log says something a person can act on.</summary>
public sealed record SweepReport(
    int AppointmentsExpired,
    int ListingsUnpublished,
    int OffersExpired,
    IReadOnlyList<Guid> AppointmentsToNudge);

/// <summary>
/// The one place a request from a company lifts the owner-side filters.
///
/// This is the same discipline the platform console follows: the lift is confined to one file, and what leaves it is
/// a projection or a number, never an owner's row. Every method here starts from the same question, "does this
/// company hold a live appointment on this unit", because that appointment is the only thing that entitles a company
/// to see anything of the owner's at all.
/// </summary>
internal static class CrossBoundary
{
    /// <summary>
    /// Every appointment on the unit that is live right now, whichever company holds it. Read without the filter
    /// because exclusivity and the cap are questions about the other companies; they stay inside this file.
    /// </summary>
    internal static async Task<List<UnitAppointment>> LiveAppointmentsAsync(AppDbContext db, Guid unitId,
        DateTimeOffset now, OwnershipOptions options, CancellationToken ct)
    {
        var zone = options.Zone;
        var candidates = await db.UnitAppointments.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.UnitId == unitId && a.Status == AppointmentStatus.Active)
            .ToListAsync(ct);

        // Liveness is decided by the clock and not by the status column, so a sweep that has not run yet cannot make a
        // lapsed appointment look like a permission.
        return candidates.Where(a => AppointmentClock.IsLive(a, now, zone)).ToList();
    }

    /// <summary>
    /// Every live appointment this company holds, across units. Used by the picker that offers a company the units it
    /// may attach a listing to, so the list and the write ask the same question and cannot disagree.
    /// </summary>
    internal static async Task<List<UnitAppointment>> LiveAppointmentsForCompanyAsync(AppDbContext db, Guid tenantId,
        DateTimeOffset now, OwnershipOptions options, CancellationToken ct)
    {
        var zone = options.Zone;
        var candidates = await db.UnitAppointments.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.CompanyTenantId == tenantId && a.Status == AppointmentStatus.Active)
            .ToListAsync(ct);

        return candidates.Where(a => AppointmentClock.IsLive(a, now, zone)).ToList();
    }

    /// <summary>The unit, seen through a live appointment, or null when this company holds none.</summary>
    internal static async Task<UnitView?> UnitForCompanyAsync(AppDbContext db, Guid tenantId, Guid unitId,
        DateTimeOffset now, OwnershipOptions options, CancellationToken ct)
    {
        var live = await LiveAppointmentsAsync(db, unitId, now, options, ct);
        var mine = live.FirstOrDefault(a => a.CompanyTenantId == tenantId);
        if (mine is null) return null;

        var unit = await db.OwnerUnits.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == unitId && u.DeletedAt == null, ct);
        if (unit is null) return null;

        return new UnitView(unit.Id, unit.ProjectName, unit.Building, unit.UnitNumber, unit.Address, unit.City,
            unit.District, unit.AreaSqm, unit.Floor, unit.Bedrooms, unit.Bathrooms, unit.Type, unit.AskingPrice,
            unit.Currency, unit.PriceChangedAt, unit.Status, mine.Id, mine.EndDate);
    }

    /// <summary>
    /// The offers this company may act on: the ones written for a buyer it registered. An offer for another company's
    /// buyer is not this company's to use, and there is no wider audience to be part of.
    /// </summary>
    internal static async Task<IReadOnlyList<OfferView>> OffersForCompanyAsync(AppDbContext db, Guid tenantId,
        Guid unitId, DateTimeOffset now, OwnershipOptions options, CancellationToken ct)
    {
        var live = await LiveAppointmentsAsync(db, unitId, now, options, ct);
        if (live.All(a => a.CompanyTenantId != tenantId)) return [];

        var mine = db.UnitEnquiries.IgnoreQueryFilters().AsNoTracking()
            .Where(e => e.UnitId == unitId && e.CompanyTenantId == tenantId)
            .Select(e => e.Id);

        var offers = await db.UnitDiscountOffers.IgnoreQueryFilters().AsNoTracking()
            .Where(o => o.UnitId == unitId && o.Status == DiscountOfferStatus.Active && o.ExpiresAt > now)
            .Where(o => mine.Contains(o.UnitEnquiryId))
            .OrderBy(o => o.ExpiresAt)
            .ToListAsync(ct);

        return offers
            .Select(o => new OfferView(o.Id, o.UnitId, o.UnitEnquiryId, o.Percentage, o.ReferencePrice, o.OfferedPrice,
                o.Currency, o.ExpiresAt))
            .ToList();
    }
}
