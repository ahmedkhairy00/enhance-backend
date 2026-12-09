using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Enhance.Api.Infrastructure.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Enhance.Api.Features.Ownership;

/// <summary>
/// The owner's number, and the only ways it may move.
///
/// A company may ask and may not make. A discount never moves it. Every move is a dated event, and the newest event is
/// the number the public page carries: that is what lets the page print "price last changed on" and be telling the
/// truth, and it is why nothing in this file ever writes a price without appending the event that explains it.
/// </summary>
public sealed class PriceBook
{
    private readonly AppDbContext _db;
    private readonly OwnershipOptions _options;

    public PriceBook(AppDbContext db, IOptions<OwnershipOptions> options)
    {
        _db = db;
        _options = options.Value;
    }

    /// <summary>The owner moves his own number.</summary>
    public async Task<Outcome<UnitPriceEvent>> SetByOwnerAsync(Guid ownerAccountId, Guid unitId, decimal price,
        string? note, DateTimeOffset now, CancellationToken ct = default)
    {
        var owner = await _db.OwnerAccounts.FirstOrDefaultAsync(o => o.Id == ownerAccountId, ct);
        if (owner is null || owner.Status != OwnerVerificationStatus.Verified)
            return Outcome<UnitPriceEvent>.Fail(Refusals.OwnerNotVerified, "Your account is not verified yet.");

        var unit = await _db.OwnerUnits.FirstOrDefaultAsync(u => u.Id == unitId, ct);
        if (unit is null)
            return Outcome<UnitPriceEvent>.Fail(Refusals.UnitNotYours, "That unit is not in your file.");

        if (price <= 0)
            return Outcome<UnitPriceEvent>.Fail(Refusals.PriceOutOfRange, "An asking price is more than zero.");

        var priceEvent = await AppendAsync(unit, price, PriceEventSource.OwnerSet, null, ownerAccountId, note, now, ct);
        await _db.SaveChangesAsync(ct);
        return Outcome<UnitPriceEvent>.Success(priceEvent);
    }

    /// <summary>A company asks the owner to move the number. Nothing changes until the owner says yes.</summary>
    public async Task<Outcome<UnitPriceChangeRequest>> RequestAsync(Guid tenantId, Guid userId, Guid unitId,
        decimal price, string? note, DateTimeOffset now, CancellationToken ct = default)
    {
        var visible = await CrossBoundary.UnitForCompanyAsync(_db, tenantId, unitId, now, _options, ct);
        if (visible is null)
            return Outcome<UnitPriceChangeRequest>.Fail(Refusals.NoLiveAppointment,
                "A price change can be asked for on a unit you are appointed to.");

        if (price <= 0)
            return Outcome<UnitPriceChangeRequest>.Fail(Refusals.PriceOutOfRange, "A price is more than zero.");

        var pending = await _db.UnitPriceChangeRequests
            .AnyAsync(r => r.UnitId == unitId && r.RequestedByTenantId == tenantId &&
                           r.Status == PriceChangeRequestStatus.Pending, ct);
        if (pending)
            return Outcome<UnitPriceChangeRequest>.Fail(Refusals.PriceRequestAlreadyPending,
                "You already have a request open on this unit.");

        var request = new UnitPriceChangeRequest
        {
            UnitId = unitId,
            OwnerAccountId = await OwnerOfAsync(unitId, ct),
            RequestedByTenantId = tenantId,
            RequestedByUserId = userId,
            ProposedPrice = price,
            Note = note,
            RequestedAt = now
        };

        _db.UnitPriceChangeRequests.Add(request);
        await _db.SaveChangesAsync(ct);
        return Outcome<UnitPriceChangeRequest>.Success(request);
    }

    /// <summary>The owner answers a request. Accepting is the only path that turns a broker's ask into a price.</summary>
    public async Task<Outcome<UnitPriceEvent>> DecideAsync(Guid ownerAccountId, Guid requestId, bool accept,
        string? note, DateTimeOffset now, CancellationToken ct = default)
    {
        var request = await _db.UnitPriceChangeRequests.FirstOrDefaultAsync(r => r.Id == requestId, ct);
        if (request is null || request.OwnerAccountId != ownerAccountId ||
            _db.CurrentOwnerAccountId != ownerAccountId)
            return Outcome<UnitPriceEvent>.Fail(Refusals.UnitNotYours, "That request is not on one of your units.");

        if (request.Status != PriceChangeRequestStatus.Pending)
            return Outcome<UnitPriceEvent>.Fail(Refusals.PriceRequestNotPending, "That request has already been answered.");

        request.Status = accept ? PriceChangeRequestStatus.Accepted : PriceChangeRequestStatus.Declined;
        request.DecidedAt = now;
        request.DecidedByOwnerAccountId = ownerAccountId;
        request.DecisionNote = note;

        if (!accept)
        {
            await _db.SaveChangesAsync(ct);
            return Outcome<UnitPriceEvent>.Fail(Refusals.PriceRequestNotPending,
                "The request was declined; the asking price has not moved.");
        }

        var unit = await _db.OwnerUnits.FirstOrDefaultAsync(u => u.Id == request.UnitId, ct);
        if (unit is null)
            return Outcome<UnitPriceEvent>.Fail(Refusals.UnitNotYours, "That unit is not in your file.");

        var priceEvent = await AppendAsync(unit, request.ProposedPrice, PriceEventSource.BrokerRequestAccepted,
            request.Id, ownerAccountId, note, now, ct);
        await _db.SaveChangesAsync(ct);
        return Outcome<UnitPriceEvent>.Success(priceEvent);
    }

    /// <summary>
    /// Append the event, move the unit, and stamp the number onto every appointed company's live listing.
    ///
    /// The stamp is a projection and it runs one way. The owner's number is the fact; the company's copy exists so the
    /// public page reads only tenant rows and so a company that never loaded the owner's table still shows the right
    /// price. No company endpoint writes it, and no discount touches it.
    /// </summary>
    private async Task<UnitPriceEvent> AppendAsync(OwnerUnit unit, decimal price, PriceEventSource source,
        Guid? requestId, Guid ownerAccountId, string? note, DateTimeOffset now, CancellationToken ct)
    {
        var priceEvent = new UnitPriceEvent
        {
            UnitId = unit.Id,
            OwnerAccountId = unit.OwnerAccountId,
            Price = price,
            Currency = unit.Currency,
            Source = source,
            PriceChangeRequestId = requestId,
            RecordedByOwnerAccountId = ownerAccountId,
            Note = note,
            RecordedAt = now
        };

        _db.UnitPriceEvents.Add(priceEvent);

        unit.AskingPrice = price;
        unit.PriceChangedAt = now;
        unit.UpdatedAt = now;

        await MirrorAsync(unit, now, ct);
        return priceEvent;
    }

    private async Task MirrorAsync(OwnerUnit unit, DateTimeOffset now, CancellationToken ct)
    {
        var zone = _options.Zone;
        var appointments = await _db.UnitAppointments.AsNoTracking()
            .Where(a => a.UnitId == unit.Id && a.Status == AppointmentStatus.Active)
            .ToListAsync(ct);

        var appointed = appointments
            .Where(a => AppointmentClock.IsLive(a, now, zone))
            .Select(a => a.CompanyTenantId)
            .Distinct()
            .ToList();

        if (appointed.Count == 0) return;

        // The tenant rows are read past their own filter because this runs in the owner's request, where the tenant is
        // empty. What is written is three columns of a listing the owner has already been appointed to, on the
        // companies named by a live appointment and no others.
        var listings = await _db.Properties.IgnoreQueryFilters()
            .Where(p => p.UnitId == unit.Id && p.DeletedAt == null && appointed.Contains(p.TenantId))
            .ToListAsync(ct);

        foreach (var listing in listings)
        {
            listing.Price = unit.AskingPrice;
            listing.Currency = unit.Currency;
            listing.PriceChangedAt = unit.PriceChangedAt;
            listing.UpdatedAt = now;
        }
    }

    private async Task<Guid> OwnerOfAsync(Guid unitId, CancellationToken ct) =>
        await _db.OwnerUnits.IgnoreQueryFilters().AsNoTracking()
            .Where(u => u.Id == unitId)
            .Select(u => u.OwnerAccountId)
            .FirstOrDefaultAsync(ct);
}
