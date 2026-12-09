using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Enhance.Api.Infrastructure.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Enhance.Api.Features.Ownership;

/// <summary>
/// The private offer. A percentage the owner enters himself, a reference to his own asking price frozen when he writes
/// it, one named buyer, and seven or fourteen days.
///
/// It is not a price and the model makes that hard to get wrong: there is no field for the discounted number, the
/// offering never writes <see cref="OwnerUnit.AskingPrice"/>, never writes a <see cref="UnitPriceEvent"/>, and never
/// reaches a company's published listing. What it does is let one broker quote one buyer a number the owner has agreed
/// to, for a fortnight, and then stop.
///
/// There is no audience to choose. An offer that any appointed broker could quote to any buyer would be a price cut
/// that never reaches the price history, and the page that prints the asking price and the date it last moved would be
/// telling a buyer something untrue. An owner who wants to reach more than one buyer changes his price, and the change
/// has a date on it.
/// </summary>
public sealed class OfferBook
{
    private readonly AppDbContext _db;
    private readonly OwnershipOptions _options;

    public OfferBook(AppDbContext db, IOptions<OwnershipOptions> options)
    {
        _db = db;
        _options = options.Value;
    }

    public async Task<Outcome<UnitDiscountOffer>> CreateAsync(Guid ownerAccountId, Guid unitId, decimal percentage,
        int days, Guid? unitEnquiryId, DateTimeOffset now, CancellationToken ct = default)
    {
        var unit = await _db.OwnerUnits.FirstOrDefaultAsync(u => u.Id == unitId, ct);
        if (unit is null)
            return Outcome<UnitDiscountOffer>.Fail(Refusals.UnitNotYours, "That unit is not in your file.");

        if (OfferTerms.Check(percentage) is { } rangeRefusal)
            return Outcome<UnitDiscountOffer>.Fail(rangeRefusal);

        if (!OfferTerms.Days.Contains(days))
            return Outcome<UnitDiscountOffer>.Fail(Refusals.OfferTermNotOffered,
                $"An offer runs for {string.Join(" or ", OfferTerms.Days)} days.");

        // An offer names a buyer. Without one it is a percentage looking for somebody to apply it to, which is the
        // price cut this shape exists to keep off the market.
        if (unitEnquiryId is null || unitEnquiryId == Guid.Empty)
            return Outcome<UnitDiscountOffer>.Fail(Refusals.OfferNeedsBuyer,
                "An offer is made to one buyer: register the enquiry first, then discount it for them.");

        var enquiry = await _db.UnitEnquiries.AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == unitEnquiryId && e.UnitId == unitId, ct);
        if (enquiry is null)
            return Outcome<UnitDiscountOffer>.Fail(Refusals.OfferNeedsBuyer,
                "That buyer is not registered on this unit.");

        // The broker has to be able to use it: an offer to a buyer whose company is no longer appointed is an offer
        // addressed to nobody.
        var live = await CrossBoundary.LiveAppointmentsAsync(_db, unitId, now, _options, ct);
        if (live.All(a => a.CompanyTenantId != enquiry.CompanyTenantId))
            return Outcome<UnitDiscountOffer>.Fail(Refusals.NoLiveAppointment,
                "The company that registered this buyer no longer holds an appointment on the unit.");

        var expiresAt = now.AddDays(days);
        if (!OfferTerms.IsOfferedTerm(now, expiresAt))
            return Outcome<UnitDiscountOffer>.Fail(Refusals.OfferTermNotOffered,
                $"An offer runs for {string.Join(" or ", OfferTerms.Days)} days.");

        var offer = new UnitDiscountOffer
        {
            UnitId = unitId,
            OwnerAccountId = unit.OwnerAccountId,
            Percentage = percentage,
            // The owner's asking price, not the price a company happens to have published. A stale published number
            // must not become a bigger discount, and a discount is never measured against somebody else's copy.
            ReferencePrice = unit.AskingPrice,
            Currency = unit.Currency,
            UnitEnquiryId = enquiry.Id,
            CreatedAt = now,
            ExpiresAt = expiresAt,
            Status = DiscountOfferStatus.Active
        };

        _db.UnitDiscountOffers.Add(offer);
        await _db.SaveChangesAsync(ct);
        return Outcome<UnitDiscountOffer>.Success(offer);
    }

    /// <summary>The owner takes an offer back before it runs out.</summary>
    public async Task<Outcome<UnitDiscountOffer>> WithdrawAsync(Guid offerId, DateTimeOffset now,
        CancellationToken ct = default)
    {
        var offer = await _db.UnitDiscountOffers.FirstOrDefaultAsync(o => o.Id == offerId, ct);
        if (offer is null)
            return Outcome<UnitDiscountOffer>.Fail(Refusals.OfferNotVisible, "That offer is not in your file.");

        offer.Status = DiscountOfferStatus.Withdrawn;
        offer.WithdrawnAt = now;
        await _db.SaveChangesAsync(ct);
        return Outcome<UnitDiscountOffer>.Success(offer);
    }

    /// <summary>The offers a broker may act on. An expired one is not among them, sweep or no sweep.</summary>
    public Task<IReadOnlyList<OfferView>> ForCompanyAsync(Guid tenantId, Guid unitId, DateTimeOffset now,
        CancellationToken ct = default) =>
        CrossBoundary.OffersForCompanyAsync(_db, tenantId, unitId, now, _options, ct);
}
