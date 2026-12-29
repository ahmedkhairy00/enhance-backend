using System.Security.Claims;
using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Enhance.Api.Features.Owner;
using Enhance.Api.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Ownership;

/// <summary>What a company types to ask for an appointment to a unit that already exists.</summary>
public sealed record AppointmentAskRequest(
    string? Mode,
    DateOnly Start,
    DateOnly End,
    decimal CommissionPercent,
    decimal LeadSplitPercent);

/// <summary>
/// The company side of the owner's flats. A company never registers a unit: it asks to be appointed to one that is
/// already registered, and until an owner approves, the flat is not there to read.
///
/// The projection that leaves this file is <see cref="UnitView"/>, which carries the flat and the number and nothing
/// about the owner, and the only route that produces one requires a live appointment. The rules themselves are in
/// <see cref="AppointmentBook"/> and <see cref="CrossBoundary"/>; nothing is decided here.
/// </summary>
public static class UnitAccessEndpoints
{
    public static IEndpointRouteBuilder MapUnitAccessEndpoints(this IEndpointRouteBuilder app)
    {
        var units = app.MapGroup("/units").WithTags("Units").RequireAuthorization("Admin");
        var appointments = app.MapGroup("/appointments").WithTags("Units").RequireAuthorization("Admin");

        units.MapGet("/{id:guid}", async (Guid id, TenantContext tenant, UnitRegister register, CancellationToken ct) =>
        {
            var view = await register.ForCompanyAsync(tenant.TenantId, id, DateTimeOffset.UtcNow, ct);

            // Not "forbidden": a company that holds no appointment, or held one that ended or was withdrawn, must not
            // learn whether the flat exists at all. A refusal that says "not yours" is a confirmation it exists.
            return view is null ? ApiResults.NotFound("That unit is not open to you.") : Results.Ok(view);
        })
        .WithName("CompanyGetUnit");

        units.MapPost("/{id:guid}/appointments", async (Guid id, AppointmentAskRequest request,
            ClaimsPrincipal principal, TenantContext tenant, AppointmentBook book, CancellationToken ct) =>
        {
            if (!Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
                return ApiResults.Forbidden();

            // The two dates are value types on the record, so a body that sends them empty used to be refused by the
            // binder with no field named. They arrive as the default now, and the refusal names them here.
            if (request.Start == default || request.End == default)
                return new FieldErrors()
                    .Custom("start", request.Start == default, "start is required.")
                    .Custom("end", request.End == default, "end is required.")
                    .Problem();

            var mode = AppointmentMode.Shared;
            if (!string.IsNullOrWhiteSpace(request.Mode) &&
                !Enum.TryParse(request.Mode, ignoreCase: true, out mode))
                return ApiResults.BadRequest("mode is exclusive or shared.");

            var outcome = await book.RequestAsync(tenant.TenantId, userId, id, mode, request.Start, request.End,
                request.CommissionPercent, request.LeadSplitPercent, DateTimeOffset.UtcNow, ct);

            if (!outcome.Ok) return OwnerUnitEndpoints.Refused(outcome.Refusal!);

            var appointment = outcome.Value!;
            return Results.Created($"/api/appointments/{appointment.Id}", new
            {
                id = appointment.Id,
                unitId = appointment.UnitId,
                mode = appointment.Mode.ToString(),
                startDate = appointment.StartDate,
                endDate = appointment.EndDate,
                commissionPercent = appointment.CommissionPercent,
                leadSplitPercent = appointment.LeadSplitPercent,
                status = appointment.Status.ToString()
            });
        })
        .WithName("CompanyAskForAppointment");

        appointments.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal principal, AppointmentBook book,
            HttpContext http, CancellationToken ct) =>
        {
            // The appointment filter decides visibility: a company finds its own and nothing else, so an id that
            // belongs to another company is refused by the book rather than compared here.
            var ip = http.Connection.RemoteIpAddress?.ToString();
            var agent = http.Request.Headers.UserAgent.ToString();

            var outcome = await book.WithdrawAsync(id, ip, agent, null, DateTimeOffset.UtcNow, ct);
            if (!outcome.Ok) return OwnerUnitEndpoints.Refused(outcome.Refusal!);

            return Results.Ok(new { id = outcome.Value!.AppointmentId, kind = outcome.Value.Kind.ToString() });
        })
        .WithName("CompanyWithdrawAppointment");

        return app;
    }
}
