using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Enhance.Api.Infrastructure.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Enhance.Api.Features.Ownership;

/// <summary>
/// Whose buyer this is.
///
/// The first enquiry for one buyer on one unit wins, across every company, and the split that follows from losing is a
/// term of the appointment rather than something two brokers agree between themselves. The claim is keyed on the buyer
/// and not on the unit: a flat has many buyers, and a stamp on the flat would hand the second company's customer to
/// the first company because somebody else walked in last month.
/// </summary>
public sealed class LeadClaimBook
{
    private readonly AppDbContext _db;
    private readonly OwnershipOptions _options;

    public LeadClaimBook(AppDbContext db, IOptions<OwnershipOptions> options)
    {
        _db = db;
        _options = options.Value;
    }

    public async Task<Outcome<UnitEnquiry>> RegisterAsync(Guid tenantId, Guid unitId, Guid? appointmentId,
        string buyerName, string? buyerPhone, string? buyerEmail, DateTimeOffset now, CancellationToken ct = default)
    {
        var buyerKey = UnitKey.Buyer(buyerPhone, buyerEmail);
        if (buyerKey is null)
            return Outcome<UnitEnquiry>.Fail(Refusals.EnquiryNeedsBuyer,
                "An enquiry needs a phone number or an email address to be registered against a buyer.");

        var live = await CrossBoundary.LiveAppointmentsAsync(_db, unitId, now, _options, ct);
        var mine = live.FirstOrDefault(a => a.CompanyTenantId == tenantId);
        if (mine is null)
            return Outcome<UnitEnquiry>.Fail(Refusals.NoLiveAppointment,
                "A lead is registered on a unit you are appointed to.");

        var enquiry = await ClaimAsync(tenantId, unitId, appointmentId ?? mine.Id, buyerName, buyerPhone, buyerEmail,
            buyerKey, now, firstAttempt: true, ct);

        return enquiry is null
            ? Outcome<UnitEnquiry>.Fail(Refusals.NoLiveAppointment, "The claim could not be recorded.")
            : Outcome<UnitEnquiry>.Success(enquiry);
    }

    private async Task<UnitEnquiry?> ClaimAsync(Guid tenantId, Guid unitId, Guid appointmentId, string buyerName,
        string? buyerPhone, string? buyerEmail, string buyerKey, DateTimeOffset now, bool firstAttempt,
        CancellationToken ct)
    {
        // The other companies' enquiries are hidden by the filter, and "did somebody get here first" is a question
        // about them. Only the winner's company id crosses back, never the enquiry.
        var winner = await _db.UnitEnquiries.IgnoreQueryFilters().AsNoTracking()
            .Where(e => e.UnitId == unitId && e.BuyerKey == buyerKey)
            .OrderBy(e => e.RegisteredAt)
            .Select(e => (Guid?)e.CompanyTenantId)
            .FirstOrDefaultAsync(ct);

        var enquiry = new UnitEnquiry
        {
            UnitId = unitId,
            OwnerAccountId = await OwnerOfAsync(unitId, ct),
            CompanyTenantId = tenantId,
            AppointmentId = appointmentId,
            BuyerName = buyerName,
            BuyerPhone = buyerPhone,
            BuyerEmail = buyerEmail,
            BuyerKey = buyerKey,
            IsFirstForBuyer = winner is null,
            LeadOwnerTenantId = winner ?? tenantId,
            RegisteredAt = now
        };

        _db.UnitEnquiries.Add(enquiry);

        try
        {
            await _db.SaveChangesAsync(ct);
            return enquiry;
        }
        catch (DbUpdateException) when (firstAttempt)
        {
            // Two companies registered the same buyer in the same instant. The filtered unique index picked one; this
            // one is recorded as the second enquiry and the lead belongs to whoever the index kept.
            _db.Entry(enquiry).State = EntityState.Detached;
            return await ClaimAsync(tenantId, unitId, appointmentId, buyerName, buyerPhone, buyerEmail, buyerKey, now,
                firstAttempt: false, ct);
        }
    }

    private async Task<Guid> OwnerOfAsync(Guid unitId, CancellationToken ct) =>
        await _db.OwnerUnits.IgnoreQueryFilters().AsNoTracking()
            .Where(u => u.Id == unitId)
            .Select(u => u.OwnerAccountId)
            .FirstOrDefaultAsync(ct);
}
