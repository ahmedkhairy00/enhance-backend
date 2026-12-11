using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain.Validation;
using Enhance.Api.Infrastructure.Tenancy;

namespace Enhance.Api.Features.Ownership;

/// <summary>
/// The units a company may attach one of its listings to.
///
/// The appointment is the owner's permission, so there is no second approval here: a company that holds a live
/// appointment on a unit may point a listing at it, and a company that does not is refused. This route is the picker;
/// the write itself is on the listing route, which asks the same question.
/// </summary>
public static class UnitLinkEndpoints
{
    public static IEndpointRouteBuilder MapUnitLinkEndpoints(this IEndpointRouteBuilder app)
    {
        var units = app.MapGroup("/units").WithTags("Units").RequireAuthorization("Admin");

        units.MapGet("/available", async (TenantContext tenant, UnitRegister register, CancellationToken ct) =>
        {
            var targets = await register.LiveUnitsAsync(tenant.TenantId, DateTimeOffset.UtcNow, ct);
            return Results.Ok(targets.Select(t => new
            {
                unitId = t.UnitId,
                label = t.Label,
                city = t.City,
                askingPrice = t.AskingPrice,
                currency = t.Currency,
                appointmentEndsOn = t.AppointmentEndsOn
            }).ToList());
        })
        .WithName("CompanyAvailableUnits");

        return app;
    }
}
