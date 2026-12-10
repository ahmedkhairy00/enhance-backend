using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Enhance.Api.Infrastructure.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Enhance.Api.Features.Ownership;

/// <summary>
/// The clock. Every appointment and every listing has one, and expired means unpublished.
///
/// Two things are true at once and the sweep is the second of them. The clock decides whether an appointment is live:
/// every read that matters asks <see cref="AppointmentClock.IsLive"/> and never the status column, so a page cannot go
/// on advertising a flat because the job that should have stopped it has not run yet. This sweep is what turns the
/// clock's answer into rows, so the database says the same thing the reads do, and what produces the nudge a week
/// before a term lapses.
///
/// It is a job and not a request, so it runs with no principal at all and is the only place that reads every
/// workspace's listings on purpose. That is why it is one file with one entry point: a cross-tenant read belongs
/// somewhere a reviewer can find it.
/// </summary>
public sealed class ExpirySweep
{
    private readonly AppDbContext _db;
    private readonly OwnershipOptions _options;

    public ExpirySweep(AppDbContext db, IOptions<OwnershipOptions> options)
    {
        _db = db;
        _options = options.Value;
    }

    public async Task<SweepReport> RunAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        var zone = _options.Zone;
        var terms = _options.Terms;

        var appointments = await _db.UnitAppointments.IgnoreQueryFilters()
            .Where(a => a.Status == AppointmentStatus.Active ||
                        a.Status == AppointmentStatus.AwaitingOwnerApproval)
            .ToListAsync(ct);

        var expired = 0;
        foreach (var appointment in appointments)
        {
            if (appointment.Status != AppointmentStatus.Active) continue;
            if (AppointmentClock.IsLive(appointment, now, zone)) continue;

            appointment.Status = AppointmentStatus.Expired;
            appointment.EndedAt = now;
            expired++;
        }

        var nudge = appointments
            .Where(a => a.Status == AppointmentStatus.Active &&
                        AppointmentClock.Phase(a, now, zone, terms.NudgeDays) == AppointmentPhase.Nudging)
            .Select(a => a.Id)
            .ToList();

        // The live set, after the expiry above, is the only thing that may keep a listing published. It is read for
        // every unit that has a listing at all, because an appointment that was withdrawn last week never ran through
        // here and the page it left behind is still up.
        var live = appointments
            .Where(a => AppointmentClock.IsLive(a, now, zone))
            .GroupBy(a => a.UnitId)
            .ToDictionary(g => g.Key, g => g.Select(a => a.CompanyTenantId).ToHashSet());

        var listings = await _db.Properties.IgnoreQueryFilters()
            .Where(p => p.UnitId != null && p.DeletedAt == null && p.IsPublished)
            .ToListAsync(ct);

        var unpublished = 0;
        foreach (var listing in listings)
        {
            var unitId = listing.UnitId!.Value;
            if (live.TryGetValue(unitId, out var companies) && companies.Contains(listing.TenantId)) continue;

            listing.IsPublished = false;
            listing.UpdatedAt = now;
            unpublished++;
        }

        var offers = await _db.UnitDiscountOffers.IgnoreQueryFilters()
            .Where(o => o.Status == DiscountOfferStatus.Active && o.ExpiresAt <= now)
            .ToListAsync(ct);

        foreach (var offer in offers) offer.Status = DiscountOfferStatus.Expired;

        await _db.SaveChangesAsync(ct);

        return new SweepReport(expired, unpublished, offers.Count, nudge);
    }
}
