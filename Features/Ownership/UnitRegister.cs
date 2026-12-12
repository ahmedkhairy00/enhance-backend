using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Enhance.Api.Infrastructure.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Enhance.Api.Features.Ownership;

/// <summary>What an owner types to register his flat. The dedup key is derived from it and never supplied by the caller.</summary>
public sealed record UnitDraft(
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
    decimal AskingPrice);

/// <summary>
/// Registering a flat, and reading it back on either side of the boundary.
///
/// The owner registers once and holds one row for the flat, whoever advertises it. The company never registers a unit:
/// it asks for an appointment to a unit that already exists, which is what stops three brokers creating three copies
/// of the same flat and the market counting it three times.
/// </summary>
public sealed class UnitRegister
{
    private readonly AppDbContext _db;
    private readonly OwnershipOptions _options;

    public UnitRegister(AppDbContext db, IOptions<OwnershipOptions> options)
    {
        _db = db;
        _options = options.Value;
    }

    /// <summary>
    /// Register a unit for its owner. The first price is written as a price event at the same time, so a unit never
    /// exists with a number that no event accounts for.
    /// </summary>
    public async Task<Outcome<OwnerUnit>> RegisterAsync(Guid ownerAccountId, UnitDraft draft, DateTimeOffset now,
        CancellationToken ct = default)
    {
        var owner = await _db.OwnerAccounts.FirstOrDefaultAsync(o => o.Id == ownerAccountId, ct);
        if (owner is null || owner.Status != OwnerVerificationStatus.Verified || !owner.IsActive)
            return Outcome<OwnerUnit>.Fail(Refusals.OwnerNotVerified,
                "An owner registers a flat once the platform has seen the deed and the national ID.");

        if (draft.AskingPrice <= 0)
            return Outcome<OwnerUnit>.Fail(Refusals.PriceOutOfRange, "An asking price is more than zero.");

        var key = UnitKey.For(draft.ProjectName, draft.Building, draft.UnitNumber, draft.Address, draft.City,
            draft.District, draft.AreaSqm);
        if (key is null)
            return Outcome<OwnerUnit>.Fail(Refusals.UnitNeedsIdentity,
                "A unit needs either a project, a building and a unit number, or an address and its area.");

        // Another owner's row is invisible through the filter, so the duplicate check has to look past it. The unique
        // index is what actually holds the rule; this is only here to answer with a sentence instead of a 500.
        var taken = await _db.OwnerUnits.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(u => u.DedupKey == key.Value.Key && u.DeletedAt == null, ct);
        if (taken)
            return Outcome<OwnerUnit>.Fail(Refusals.UnitAlreadyRegistered,
                "This unit is already registered. Ask its owner to add you, or contact support with the deed.");

        var unit = new OwnerUnit
        {
            OwnerAccountId = ownerAccountId,
            ProjectName = draft.ProjectName,
            Building = draft.Building,
            UnitNumber = draft.UnitNumber,
            Address = draft.Address,
            City = draft.City,
            District = draft.District,
            DedupKey = key.Value.Key,
            IdentitySource = key.Value.Source,
            AreaSqm = draft.AreaSqm,
            Floor = draft.Floor,
            Bedrooms = draft.Bedrooms,
            Bathrooms = draft.Bathrooms,
            Type = draft.Type,
            AskingPrice = draft.AskingPrice,
            PriceChangedAt = now,
            CreatedAt = now,
            UpdatedAt = now
        };

        _db.OwnerUnits.Add(unit);
        _db.UnitPriceEvents.Add(new UnitPriceEvent
        {
            UnitId = unit.Id,
            OwnerAccountId = ownerAccountId,
            Price = unit.AskingPrice,
            Currency = unit.Currency,
            Source = PriceEventSource.OwnerSet,
            RecordedByOwnerAccountId = ownerAccountId,
            Note = "Registered",
            RecordedAt = now
        });

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return Outcome<OwnerUnit>.Fail(Refusals.UnitAlreadyRegistered,
                "This unit is already registered. Ask its owner to add you, or contact support with the deed.");
        }

        return Outcome<OwnerUnit>.Success(unit);
    }

    /// <summary>The owner's own unit, or a refusal that says nothing about whether the id exists.</summary>
    public async Task<Outcome<OwnerUnit>> MineAsync(Guid unitId, CancellationToken ct = default)
    {
        var unit = await _db.OwnerUnits.FirstOrDefaultAsync(u => u.Id == unitId, ct);
        return unit is null
            ? Outcome<OwnerUnit>.Fail(Refusals.UnitNotYours, "That unit is not in your file.")
            : Outcome<OwnerUnit>.Success(unit);
    }

    /// <summary>One unit a company may attach a listing to: the flat, the owner's number, and when the permission ends.</summary>
    public sealed record LinkTarget(Guid UnitId, string Label, string City, decimal AskingPrice, string Currency,
        DateOnly AppointmentEndsOn);

    /// <summary>
    /// The units this company holds a live appointment on. This is the only list a picker may offer, and it is built
    /// from the same liveness rule the write and the publish gate use.
    /// </summary>
    public async Task<IReadOnlyList<LinkTarget>> LiveUnitsAsync(Guid tenantId, DateTimeOffset now,
        CancellationToken ct = default)
    {
        var live = await CrossBoundary.LiveAppointmentsForCompanyAsync(_db, tenantId, now, _options, ct);
        if (live.Count == 0) return [];

        var unitIds = live.Select(a => a.UnitId).Distinct().ToList();
        var units = await _db.OwnerUnits.IgnoreQueryFilters().AsNoTracking()
            .Where(u => unitIds.Contains(u.Id) && u.DeletedAt == null)
            .ToListAsync(ct);
        var byId = units.ToDictionary(u => u.Id);

        var targets = new List<LinkTarget>();
        foreach (var appointment in live.OrderBy(a => a.EndDate))
        {
            if (!byId.TryGetValue(appointment.UnitId, out var unit)) continue;
            targets.Add(new LinkTarget(unit.Id, Label(unit), unit.City, unit.AskingPrice, unit.Currency,
                appointment.EndDate));
        }

        return targets;
    }

    /// <summary>
    /// The unit a listing may be attached to, or a refusal. The picker hides the units a company does not hold; this is
    /// what refuses the write when the id arrives from somewhere else, so hiding and refusing cannot disagree.
    /// </summary>
    public async Task<Outcome<LinkTarget>> LinkTargetAsync(Guid tenantId, Guid unitId, DateTimeOffset now,
        CancellationToken ct = default)
    {
        var live = await CrossBoundary.LiveAppointmentsAsync(_db, unitId, now, _options, ct);
        var mine = live.FirstOrDefault(a => a.CompanyTenantId == tenantId);
        if (mine is null)
            return Outcome<LinkTarget>.Fail(Refusals.NoLiveAppointment,
                "A listing is attached to a unit you hold a live appointment on. Ask the owner to appoint you.");

        var unit = await _db.OwnerUnits.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == unitId && u.DeletedAt == null, ct);
        if (unit is null)
            return Outcome<LinkTarget>.Fail(Refusals.UnitNotFound, "That unit is not registered.");

        return Outcome<LinkTarget>.Success(new LinkTarget(unit.Id, Label(unit), unit.City, unit.AskingPrice,
            unit.Currency, mine.EndDate));
    }

    /// <summary>The flat as a person reads it in a picker: project, building, unit number, or the address.</summary>
    public static string Label(OwnerUnit unit)
    {
        var parts = new[] { unit.ProjectName, unit.Building, unit.UnitNumber }
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToList();
        if (parts.Count > 0) return string.Join(" / ", parts);
        return string.IsNullOrWhiteSpace(unit.Address) ? unit.City : $"{unit.Address}, {unit.City}";
    }

    /// <summary>The unit as a company may see it: only through a live appointment, and only as a projection.</summary>
    public Task<UnitView?> ForCompanyAsync(Guid tenantId, Guid unitId, DateTimeOffset now, CancellationToken ct = default) =>
        CrossBoundary.UnitForCompanyAsync(_db, tenantId, unitId, now, _options, ct);

    /// <summary>
    /// The owner's current number, so a company's screen can compare what it holds against what the owner set. Read
    /// past the filter for the price only: the number is the one thing about an appointed unit a company may hold.
    /// </summary>
    public Task<decimal?> AskingPriceAsync(Guid unitId, CancellationToken ct = default) =>
        _db.OwnerUnits.IgnoreQueryFilters().AsNoTracking()
            .Where(u => u.Id == unitId && u.DeletedAt == null)
            .Select(u => (decimal?)u.AskingPrice)
            .FirstOrDefaultAsync(ct);

    /// <summary>
    /// Whether this company may publish a listing for this unit right now. The publish rule is one question and it is
    /// asked here, so an endpoint that publishes and the sweep that unpublishes cannot answer it differently.
    /// </summary>
    public async Task<bool> MayPublishAsync(Guid tenantId, Guid unitId, DateTimeOffset now, CancellationToken ct = default)
    {
        var live = await CrossBoundary.LiveAppointmentsAsync(_db, unitId, now, _options, ct);
        return live.Any(a => a.CompanyTenantId == tenantId);
    }
}
