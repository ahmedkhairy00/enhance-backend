using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Enhance.Api.Infrastructure.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Enhance.Api.Features.Ownership;

/// <summary>
/// The appointments. A company asks, the owner approves, and the approval is the permission: the listing may be
/// published while it lasts and stops being published when it ends, whether anybody remembered to stop it or not.
///
/// The approval is recorded as an event with who, when and from where. That is not audit decoration: the owner's
/// consent is the thing every market research note in the brief says the whole arrangement rests on, and consent that
/// cannot be attributed is not consent.
/// </summary>
public sealed class AppointmentBook
{
    private readonly AppDbContext _db;
    private readonly OwnershipOptions _options;

    public AppointmentBook(AppDbContext db, IOptions<OwnershipOptions> options)
    {
        _db = db;
        _options = options.Value;
    }

    /// <summary>A licensed company asks to be appointed to a unit.</summary>
    public async Task<Outcome<UnitAppointment>> RequestAsync(Guid tenantId, Guid userId, Guid unitId,
        AppointmentMode mode, DateOnly start, DateOnly end, decimal commissionPercent, decimal leadSplitPercent,
        DateTimeOffset now, CancellationToken ct = default)
    {
        var company = await _db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tenantId, ct);
        if (company is null || !company.IsActive)
            return Outcome<UnitAppointment>.Fail(Refusals.CompanyNotVerified, "This workspace is not active.");

        // The licence is what the owner is being asked to trust. A workspace that has not had one checked cannot be
        // appointed, which is why the licence columns are read here and nowhere else.
        if (!company.IsLicensed)
            return Outcome<UnitAppointment>.Fail(Refusals.CompanyNotVerified,
                "An owner can appoint a company whose licence the platform has verified.");

        var terms = _options.Terms;
        var today = _options.Today(now);
        if (end < today || start < today)
            return Outcome<UnitAppointment>.Fail(Refusals.AppointmentInThePast, "An appointment starts today or later.");

        if (terms.CheckTerm(start, end) is { } termRefusal)
            return Outcome<UnitAppointment>.Fail(termRefusal);
        if (terms.CheckCommission(commissionPercent) is { } commissionRefusal)
            return Outcome<UnitAppointment>.Fail(commissionRefusal);
        if (leadSplitPercent is < 0 or > 100)
            return Outcome<UnitAppointment>.Fail(Refusals.CommissionOutOfRange, "A lead split is between 0% and 100%.");

        var unit = await _db.OwnerUnits.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == unitId && u.DeletedAt == null, ct);
        if (unit is null)
            return Outcome<UnitAppointment>.Fail(Refusals.UnitNotFound, "That unit is not registered.");

        var live = await CrossBoundary.LiveAppointmentsAsync(_db, unitId, now, _options, ct);

        if (live.Any(a => a.CompanyTenantId == tenantId))
            return Outcome<UnitAppointment>.Fail(Refusals.AppointmentAlreadyLive,
                "You already hold an appointment to this unit.");

        if (mode == AppointmentMode.Exclusive && live.Count > 0)
            return Outcome<UnitAppointment>.Fail(Refusals.ExclusiveAppointmentHeld,
                "This unit is already appointed, so a new appointment has to be shared.");

        if (live.Select(a => a.CompanyTenantId).Distinct().Count() >= terms.MaxCompaniesPerUnit)
            return Outcome<UnitAppointment>.Fail(Refusals.TooManyCompaniesAppointed,
                $"This unit is already appointed to {terms.MaxCompaniesPerUnit} companies.");

        var pending = await _db.UnitAppointments
            .AnyAsync(a => a.UnitId == unitId && a.CompanyTenantId == tenantId &&
                           a.Status == AppointmentStatus.AwaitingOwnerApproval, ct);
        if (pending)
            return Outcome<UnitAppointment>.Fail(Refusals.AppointmentPending,
                "Your request for this unit is waiting for the owner.");

        var appointment = new UnitAppointment
        {
            UnitId = unitId,
            OwnerAccountId = unit.OwnerAccountId,
            CompanyTenantId = tenantId,
            BrokerUserId = userId,
            Mode = mode,
            StartDate = start,
            EndDate = end,
            CommissionPercent = commissionPercent,
            LeadSplitPercent = leadSplitPercent,
            Status = AppointmentStatus.AwaitingOwnerApproval,
            CreatedByUserId = userId,
            CreatedAt = now
        };

        _db.UnitAppointments.Add(appointment);

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // The filtered unique index refused a second live exclusive appointment on this unit: another company was
            // approved between the check above and this insert.
            return Outcome<UnitAppointment>.Fail(Refusals.ExclusiveAppointmentHeld,
                "This unit is already appointed exclusively.");
        }

        return Outcome<UnitAppointment>.Success(appointment);
    }

    /// <summary>The owner approves. This is the moment the company becomes allowed to publish.</summary>
    public Task<Outcome<AppointmentDecision>> ApproveAsync(Guid ownerAccountId, Guid appointmentId,
        string? ipAddress, string? userAgent, string? note, DateTimeOffset now, CancellationToken ct = default) =>
        DecideAsync(ownerAccountId, appointmentId, AppointmentDecisionKind.Approved, AppointmentActor.Owner,
            ipAddress, userAgent, note, now, ct);

    /// <summary>The owner declines. A declined appointment never published anything and never will.</summary>
    public Task<Outcome<AppointmentDecision>> DeclineAsync(Guid ownerAccountId, Guid appointmentId,
        string? ipAddress, string? userAgent, string? note, DateTimeOffset now, CancellationToken ct = default) =>
        DecideAsync(ownerAccountId, appointmentId, AppointmentDecisionKind.Declined, AppointmentActor.Owner,
            ipAddress, userAgent, note, now, ct);

    /// <summary>A company ends its own appointment early. The owner is told by the decision row, not by a phone call.</summary>
    public Task<Outcome<AppointmentDecision>> WithdrawAsync(Guid appointmentId, string? ipAddress, string? userAgent,
        string? note, DateTimeOffset now, CancellationToken ct = default) =>
        DecideAsync(null, appointmentId, AppointmentDecisionKind.Withdrawn, AppointmentActor.Company,
            ipAddress, userAgent, note, now, ct);

    private async Task<Outcome<AppointmentDecision>> DecideAsync(Guid? ownerAccountId, Guid appointmentId,
        AppointmentDecisionKind kind, AppointmentActor actor, string? ipAddress, string? userAgent, string? note,
        DateTimeOffset now, CancellationToken ct)
    {
        // The filter decides who may even find the row: the owner finds every appointment on his units, a company
        // finds its own. Nothing here has to compare ids to know whether the caller is entitled to it.
        var appointment = await _db.UnitAppointments.FirstOrDefaultAsync(a => a.Id == appointmentId, ct);
        if (appointment is null)
            return Outcome<AppointmentDecision>.Fail(Refusals.AppointmentNotYours, "That appointment is not yours.");

        // The filter shows the row to both parties, which is what an appointment is, so it cannot be what decides who
        // may do what to it. The owner approves and the company withdraws, and each is checked against the row rather
        // than against the filter: a company that can read its own appointment must still not be able to approve it.
        if (actor == AppointmentActor.Owner &&
            (ownerAccountId is null || ownerAccountId != appointment.OwnerAccountId ||
             _db.CurrentOwnerAccountId != ownerAccountId))
            return Outcome<AppointmentDecision>.Fail(Refusals.AppointmentNotYours,
                "Only the owner of the unit decides on this appointment.");
        if (actor == AppointmentActor.Company &&
            (_db.CurrentTenantId == Guid.Empty || appointment.CompanyTenantId != _db.CurrentTenantId))
            return Outcome<AppointmentDecision>.Fail(Refusals.AppointmentNotYours,
                "Only the appointed company can end its own appointment.");

        if (appointment.Status != AppointmentStatus.AwaitingOwnerApproval &&
            !(kind == AppointmentDecisionKind.Withdrawn && appointment.Status == AppointmentStatus.Active))
            return Outcome<AppointmentDecision>.Fail(Refusals.AppointmentAlreadyDecided,
                "That appointment has already been decided.");

        if (AppointmentClock.Phase(appointment, now, _options.Zone, _options.NudgeDays) == AppointmentPhase.Lapsed)
            return Outcome<AppointmentDecision>.Fail(Refusals.AppointmentInThePast, "That appointment has already ended.");

        if (kind == AppointmentDecisionKind.Approved && appointment.Mode == AppointmentMode.Exclusive)
        {
            var live = await CrossBoundary.LiveAppointmentsAsync(_db, appointment.UnitId, now, _options, ct);
            if (live.Any(a => a.Id != appointment.Id))
                return Outcome<AppointmentDecision>.Fail(Refusals.ExclusiveAppointmentHeld,
                    "Another company already holds a live appointment on this unit, so this one cannot be exclusive.");
        }

        appointment.Status = kind switch
        {
            AppointmentDecisionKind.Approved => AppointmentStatus.Active,
            AppointmentDecisionKind.Declined => AppointmentStatus.Declined,
            _ => AppointmentStatus.Withdrawn
        };

        if (kind == AppointmentDecisionKind.Approved)
        {
            appointment.ApprovedByOwnerAccountId = ownerAccountId;
            appointment.ApprovedAt = now;
        }
        else
        {
            appointment.EndedAt = now;
        }

        var decision = new AppointmentDecision
        {
            AppointmentId = appointment.Id,
            UnitId = appointment.UnitId,
            OwnerAccountId = appointment.OwnerAccountId,
            CompanyTenantId = appointment.CompanyTenantId,
            Kind = kind,
            Actor = actor,
            ActorOwnerAccountId = actor == AppointmentActor.Owner ? ownerAccountId : null,
            ActorTenantId = actor == AppointmentActor.Company ? appointment.CompanyTenantId : null,
            ActorUserId = actor == AppointmentActor.Company ? appointment.BrokerUserId : null,
            IpAddress = ipAddress,
            UserAgent = userAgent,
            Note = note,
            DecidedAt = now
        };

        _db.AppointmentDecisions.Add(decision);
        await _db.SaveChangesAsync(ct);
        return Outcome<AppointmentDecision>.Success(decision);
    }
}
