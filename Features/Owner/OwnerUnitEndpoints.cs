using System.Security.Claims;
using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Enhance.Api.Features.Ownership;
using Enhance.Api.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Owner;

/// <summary>What an owner types to register a flat. The dedup key is derived from it on the server.</summary>
public sealed record UnitRegistrationRequest(
    string? ProjectName,
    string? Building,
    string? UnitNumber,
    string? Address,
    string? City,
    string? District,
    double AreaSqm,
    int? Floor,
    int? Bedrooms,
    int? Bathrooms,
    string? Type,
    decimal AskingPrice);

/// <summary>The owner's own flat as the API says it. Every field here is his.</summary>
public sealed record OwnerUnitDto(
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
    string Type,
    decimal AskingPrice,
    string Currency,
    DateTimeOffset PriceChangedAt,
    string Status,
    DateTimeOffset CreatedAt);

/// <summary>
/// An appointment on one of the owner's flats. The company's name and licence state are on it because that is what he
/// is being asked to trust when he approves.
/// </summary>
public sealed record OwnerAppointmentDto(
    Guid Id,
    Guid UnitId,
    string UnitLabel,
    Guid CompanyTenantId,
    string? CompanyName,
    bool CompanyIsLicensed,
    string Mode,
    DateOnly StartDate,
    DateOnly EndDate,
    decimal CommissionPercent,
    decimal LeadSplitPercent,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ApprovedAt);

/// <summary>
/// The owner's flats and the appointments on them. Registration and the two decisions, nothing else: the price, the
/// discount and the publish gate are their own routes and their own review.
///
/// Every lookup of an owner row goes through the owner filter, which only a signed owner claim fills, so a route here
/// cannot be talked into reading another owner's flat by passing an id.
/// </summary>
public static class OwnerUnitEndpoints
{
    public static IEndpointRouteBuilder MapOwnerUnitEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/owner").WithTags("Owner: units").RequireAuthorization("owner");

        group.MapPost("/units", async (UnitRegistrationRequest request, ClaimsPrincipal principal, AppDbContext db,
            UnitRegister register, CancellationToken ct) =>
        {
            if (OwnerId(principal) is not { } ownerId) return ApiResults.Forbidden();

            var city = (request.City ?? string.Empty).Trim();
            if (city.Length == 0) return ApiResults.BadRequest("city is required.");
            if (request.AreaSqm <= 0) return ApiResults.BadRequest("areaSqm is more than zero.");

            var type = PropertyType.Apartment;
            if (!string.IsNullOrWhiteSpace(request.Type) &&
                !Enum.TryParse(request.Type, ignoreCase: true, out type))
                return ApiResults.BadRequest("type is not a property type this platform knows.");

            var draft = new UnitDraft(request.ProjectName, request.Building, request.UnitNumber, request.Address, city,
                request.District, request.AreaSqm, request.Floor, request.Bedrooms, request.Bathrooms, type,
                request.AskingPrice);

            var now = DateTimeOffset.UtcNow;
            var outcome = await register.RegisterAsync(ownerId, draft, now, ct);
            if (!outcome.Ok)
            {
                // Typing the same flat twice is the normal case, not an error: answer with a sentence the owner can act
                // on, and say which of the two situations he is in, because the next step is different for each.
                if (outcome.Refusal!.Code == Refusals.UnitAlreadyRegistered)
                {
                    var existing = await ExistingUnitAsync(db, draft, ct);
                    if (existing is { } mine && mine.OwnerAccountId == ownerId)
                        return ApiResults.Conflict(
                            $"This flat is already in your file at {mine.AskingPrice:0.##} {mine.Currency}. " +
                            "Open it to change the price instead of registering it again.");
                    return ApiResults.Conflict(outcome.Refusal.Message);
                }

                return Refused(outcome.Refusal);
            }

            return Results.Created($"/api/owner/units/{outcome.Value!.Id}", ToDto(outcome.Value));
        })
        .WithName("OwnerRegisterUnit");

        group.MapGet("/units", async (ClaimsPrincipal principal, AppDbContext db, CancellationToken ct) =>
        {
            if (OwnerId(principal) is null) return ApiResults.Forbidden();

            // The owner filter is the scope: this list is the caller's file and cannot be widened by a parameter.
            var units = await db.OwnerUnits.AsNoTracking()
                .OrderByDescending(u => u.CreatedAt)
                .ToListAsync(ct);

            return Results.Ok(units.Select(ToDto).ToList());
        })
        .WithName("OwnerListUnits");

        group.MapGet("/units/{id:guid}", async (Guid id, ClaimsPrincipal principal, UnitRegister register,
            CancellationToken ct) =>
        {
            if (OwnerId(principal) is null) return ApiResults.Forbidden();

            var outcome = await register.MineAsync(id, ct);
            return outcome.Ok ? Results.Ok(ToDto(outcome.Value!)) : Refused(outcome.Refusal!);
        })
        .WithName("OwnerGetUnit");

        group.MapGet("/appointments", async (ClaimsPrincipal principal, AppDbContext db, CancellationToken ct) =>
        {
            if (OwnerId(principal) is null) return ApiResults.Forbidden();

            // The filter shows the owner every appointment on his units and nothing else.
            var rows = await db.UnitAppointments.AsNoTracking()
                .OrderByDescending(a => a.CreatedAt)
                .ToListAsync(ct);

            var unitIds = rows.Select(a => a.UnitId).Distinct().ToList();
            var units = await db.OwnerUnits.AsNoTracking()
                .Where(u => unitIds.Contains(u.Id))
                .ToListAsync(ct);

            // A company's name is not the owner's data to browse, but it is the one thing he needs to answer the
            // request in front of him, so it is read past the tenant filter for exactly the companies that asked.
            var tenantIds = rows.Select(a => a.CompanyTenantId).Distinct().ToList();
            var companies = await db.Tenants.AsNoTracking()
                .Where(t => tenantIds.Contains(t.Id))
                .Select(t => new { t.Id, t.Name, t.LicenceVerifiedAt })
                .ToListAsync(ct);

            var labels = units.ToDictionary(u => u.Id, Label);
            var byTenant = companies.ToDictionary(c => c.Id);

            var list = rows.Select(a =>
            {
                byTenant.TryGetValue(a.CompanyTenantId, out var company);
                return new OwnerAppointmentDto(a.Id, a.UnitId, labels.TryGetValue(a.UnitId, out var label) ? label : "Unit",
                    a.CompanyTenantId, company?.Name, company?.LicenceVerifiedAt is not null, a.Mode.ToString(),
                    a.StartDate, a.EndDate, a.CommissionPercent, a.LeadSplitPercent, a.Status.ToString(), a.CreatedAt,
                    a.ApprovedAt);
            }).ToList();

            return Results.Ok(list);
        })
        .WithName("OwnerListAppointments");

        group.MapPost("/appointments/{id:guid}/approve", (Guid id, OwnerDecisionRequest? request, ClaimsPrincipal principal,
                AppointmentBook book, HttpContext http, CancellationToken ct) =>
            DecideAsync(id, request, principal, book, http, approve: true, ct))
        .WithName("OwnerApproveAppointment");

        group.MapPost("/appointments/{id:guid}/decline", (Guid id, OwnerDecisionRequest? request, ClaimsPrincipal principal,
                AppointmentBook book, HttpContext http, CancellationToken ct) =>
            DecideAsync(id, request, principal, book, http, approve: false, ct))
        .WithName("OwnerDeclineAppointment");

        return app;
    }

    private static async Task<IResult> DecideAsync(Guid id, OwnerDecisionRequest? request, ClaimsPrincipal principal,
        AppointmentBook book, HttpContext http, bool approve, CancellationToken ct)
    {
        if (OwnerId(principal) is not { } ownerId) return ApiResults.Forbidden();

        var ip = http.Connection.RemoteIpAddress?.ToString();
        var agent = http.Request.Headers.UserAgent.ToString();
        var now = DateTimeOffset.UtcNow;

        var outcome = approve
            ? await book.ApproveAsync(ownerId, id, ip, agent, request?.Note, now, ct)
            : await book.DeclineAsync(ownerId, id, ip, agent, request?.Note, now, ct);

        if (!outcome.Ok) return Refused(outcome.Refusal!);

        var decision = outcome.Value!;
        return Results.Ok(new { id = decision.AppointmentId, kind = decision.Kind.ToString(), at = decision.DecidedAt });
    }

    /// <summary>The flat that already holds this identity, read past the filter because it may belong to someone else.</summary>
    private static async Task<OwnerUnit?> ExistingUnitAsync(AppDbContext db, UnitDraft draft, CancellationToken ct)
    {
        var key = UnitKey.For(draft.ProjectName, draft.Building, draft.UnitNumber, draft.Address, draft.City,
            draft.District, draft.AreaSqm);
        if (key is null) return null;

        return await db.OwnerUnits.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(u => u.DedupKey == key.Value.Key && u.DeletedAt == null, ct);
    }

    internal static Guid? OwnerId(ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirstValue(OwnerClaims.OwnerClaim), out var id) ? id : null;

    internal static OwnerUnitDto ToDto(OwnerUnit unit) =>
        new(unit.Id, unit.ProjectName, unit.Building, unit.UnitNumber, unit.Address, unit.City, unit.District,
            unit.AreaSqm, unit.Floor, unit.Bedrooms, unit.Bathrooms, unit.Type.ToString(), unit.AskingPrice,
            unit.Currency, unit.PriceChangedAt, unit.Status.ToString(), unit.CreatedAt);

    internal static string Label(OwnerUnit unit)
    {
        var parts = new[] { unit.ProjectName, unit.Building, unit.UnitNumber }
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToList();
        if (parts.Count > 0) return string.Join(" / ", parts);
        return string.IsNullOrWhiteSpace(unit.Address) ? unit.City : $"{unit.Address}, {unit.City}";
    }

    /// <summary>A refusal turned into the response shape the rest of the API uses, chosen by what the caller can do about it.</summary>
    internal static IResult Refused(Refusal refusal) => refusal.Code switch
    {
        Refusals.OwnerNotVerified or Refusals.CompanyNotVerified => ApiResults.Forbidden(refusal.Message),
        Refusals.UnitNotYours or Refusals.UnitNotFound or Refusals.AppointmentNotYours or Refusals.NoLiveAppointment
            => ApiResults.NotFound(refusal.Message),
        Refusals.UnitNeedsIdentity or Refusals.PriceOutOfRange or Refusals.AppointmentInThePast
            or Refusals.AppointmentTermOutOfRange or Refusals.CommissionOutOfRange or Refusals.OfferOutOfRange
            or Refusals.OfferTermNotOffered or Refusals.OfferNeedsBuyer
            => ApiResults.BadRequest(refusal.Message),
        _ => ApiResults.Conflict(refusal.Message)
    };
}

/// <summary>What the owner can add when he decides: a line for the company to read, and nothing else.</summary>
public sealed record OwnerDecisionRequest(string? Note);
