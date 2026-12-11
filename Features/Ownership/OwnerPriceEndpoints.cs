using System.Security.Claims;
using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Enhance.Api.Features.Owner;
using Enhance.Api.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Ownership;

public sealed record OwnerPriceRequest(decimal Price, string? Note);
public sealed record CompanyPriceRequest(decimal Price, string? Note);
public sealed record PriceDecisionRequest(bool Accept, string? Note);
public sealed record OfferRequest(decimal Percentage, int Days, Guid? UnitEnquiryId);
public sealed record EnquiryRequest(string? BuyerName, string? BuyerPhone, string? BuyerEmail);

/// <summary>
/// The owner's number and the private discount, over HTTP.
///
/// Nothing here decides a rule. The price rules are in <see cref="PriceBook"/> (a company asks, the owner answers, a
/// move is always a dated event) and the offer rules are in <see cref="OfferBook"/> (a percentage, one named buyer,
/// seven or fourteen days, never a price). What these routes add is the door, the owner's history, and the one question
/// a company screen needs answered before it draws a publish button.
/// </summary>
public static class OwnerPriceEndpoints
{
    public static IEndpointRouteBuilder MapOwnerPriceEndpoints(this IEndpointRouteBuilder app)
    {
        var owner = app.MapGroup("/owner").WithTags("Owner: price").RequireAuthorization("owner");
        var company = app.MapGroup("/units").WithTags("Units").RequireAuthorization("Admin");

        owner.MapPost("/units/{id:guid}/price", async (Guid id, OwnerPriceRequest request, ClaimsPrincipal principal,
            PriceBook prices, CancellationToken ct) =>
        {
            if (OwnerUnitEndpoints.OwnerId(principal) is not { } ownerId) return ApiResults.Forbidden();

            var outcome = await prices.SetByOwnerAsync(ownerId, id, request.Price, request.Note,
                DateTimeOffset.UtcNow, ct);
            if (!outcome.Ok) return OwnerUnitEndpoints.Refused(outcome.Refusal!);

            var moved = outcome.Value!;
            return Results.Ok(new { unitId = moved.UnitId, price = moved.Price, currency = moved.Currency, at = moved.RecordedAt });
        })
        .WithName("OwnerSetPrice");

        // The history is the point of the price being an event: an owner can see every move he made and when.
        owner.MapGet("/units/{id:guid}/price-events", async (Guid id, ClaimsPrincipal principal, AppDbContext db,
            CancellationToken ct) =>
        {
            if (OwnerUnitEndpoints.OwnerId(principal) is null) return ApiResults.Forbidden();

            var mine = await db.OwnerUnits.AsNoTracking().AnyAsync(u => u.Id == id, ct);
            if (!mine) return ApiResults.NotFound("That unit is not in your file.");

            var events = await db.UnitPriceEvents.AsNoTracking()
                .Where(e => e.UnitId == id)
                .OrderByDescending(e => e.RecordedAt)
                .ToListAsync(ct);

            return Results.Ok(events.Select(e => new
            {
                id = e.Id,
                price = e.Price,
                currency = e.Currency,
                source = e.Source.ToString(),
                note = e.Note,
                recordedAt = e.RecordedAt
            }).ToList());
        })
        .WithName("OwnerPriceHistory");

        owner.MapGet("/price-requests", async (ClaimsPrincipal principal, AppDbContext db, CancellationToken ct) =>
        {
            if (OwnerUnitEndpoints.OwnerId(principal) is null) return ApiResults.Forbidden();

            var rows = await db.UnitPriceChangeRequests.AsNoTracking()
                .OrderByDescending(r => r.RequestedAt)
                .ToListAsync(ct);

            var tenantIds = rows.Select(r => r.RequestedByTenantId).Distinct().ToList();
            var names = await db.Tenants.AsNoTracking()
                .Where(t => tenantIds.Contains(t.Id))
                .Select(t => new { t.Id, t.Name })
                .ToListAsync(ct);
            var byId = names.ToDictionary(n => n.Id, n => n.Name);

            return Results.Ok(rows.Select(r => new
            {
                id = r.Id,
                unitId = r.UnitId,
                companyName = byId.TryGetValue(r.RequestedByTenantId, out var name) ? name : null,
                proposedPrice = r.ProposedPrice,
                note = r.Note,
                status = r.Status.ToString(),
                requestedAt = r.RequestedAt,
                decidedAt = r.DecidedAt
            }).ToList());
        })
        .WithName("OwnerPriceRequests");

        owner.MapPost("/price-requests/{id:guid}/decide", async (Guid id, PriceDecisionRequest request,
            ClaimsPrincipal principal, PriceBook prices, AppDbContext db, CancellationToken ct) =>
        {
            if (OwnerUnitEndpoints.OwnerId(principal) is not { } ownerId) return ApiResults.Forbidden();

            var outcome = await prices.DecideAsync(ownerId, id, request.Accept, request.Note, DateTimeOffset.UtcNow, ct);
            if (outcome.Ok)
                return Results.Ok(new
                {
                    id, status = PriceChangeRequestStatus.Accepted.ToString(), accepted = true,
                    price = outcome.Value!.Price, at = outcome.Value.RecordedAt
                });

            // A declined request comes back from the book as a refusal that says the price did not move, because
            // nothing was appended. The decline itself did happen, so it is answered as the decision it is and the
            // refusal's sentence is carried as the message. Left as the book has it: the rule is not mine to change.
            var row = await db.UnitPriceChangeRequests.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
            if (row is { Status: PriceChangeRequestStatus.Declined })
                return Results.Ok(new
                {
                    id, status = row.Status.ToString(), accepted = false,
                    message = outcome.Refusal!.Message, at = row.DecidedAt
                });

            return OwnerUnitEndpoints.Refused(outcome.Refusal!);
        })
        .WithName("OwnerDecidePriceRequest");

        owner.MapPost("/units/{id:guid}/offers", async (Guid id, OfferRequest request, ClaimsPrincipal principal,
            OfferBook offers, CancellationToken ct) =>
        {
            if (OwnerUnitEndpoints.OwnerId(principal) is not { } ownerId) return ApiResults.Forbidden();

            var outcome = await offers.CreateAsync(ownerId, id, request.Percentage, request.Days,
                request.UnitEnquiryId, DateTimeOffset.UtcNow, ct);
            if (!outcome.Ok) return OwnerUnitEndpoints.Refused(outcome.Refusal!);

            var offer = outcome.Value!;
            return Results.Created($"/api/owner/offers/{offer.Id}", new
            {
                id = offer.Id,
                unitId = offer.UnitId,
                percentage = offer.Percentage,
                referencePrice = offer.ReferencePrice,
                offeredPrice = offer.OfferedPrice,
                currency = offer.Currency,
                expiresAt = offer.ExpiresAt,
                status = offer.Status.ToString()
            });
        })
        .WithName("OwnerCreateOffer");

        owner.MapGet("/units/{id:guid}/offers", async (Guid id, ClaimsPrincipal principal, AppDbContext db,
            CancellationToken ct) =>
        {
            if (OwnerUnitEndpoints.OwnerId(principal) is null) return ApiResults.Forbidden();

            var mine = await db.OwnerUnits.AsNoTracking().AnyAsync(u => u.Id == id, ct);
            if (!mine) return ApiResults.NotFound("That unit is not in your file.");

            var rows = await db.UnitDiscountOffers.AsNoTracking()
                .Where(o => o.UnitId == id)
                .OrderByDescending(o => o.CreatedAt)
                .ToListAsync(ct);

            return Results.Ok(rows.Select(o => new
            {
                id = o.Id,
                unitEnquiryId = o.UnitEnquiryId,
                percentage = o.Percentage,
                referencePrice = o.ReferencePrice,
                offeredPrice = o.OfferedPrice,
                currency = o.Currency,
                status = o.Status.ToString(),
                createdAt = o.CreatedAt,
                expiresAt = o.ExpiresAt
            }).ToList());
        })
        .WithName("OwnerListOffers");

        owner.MapDelete("/offers/{id:guid}", async (Guid id, ClaimsPrincipal principal, OfferBook offers,
            CancellationToken ct) =>
        {
            if (OwnerUnitEndpoints.OwnerId(principal) is null) return ApiResults.Forbidden();

            var outcome = await offers.WithdrawAsync(id, DateTimeOffset.UtcNow, ct);
            if (!outcome.Ok) return OwnerUnitEndpoints.Refused(outcome.Refusal!);

            return Results.Ok(new { id = outcome.Value!.Id, status = outcome.Value.Status.ToString() });
        })
        .WithName("OwnerWithdrawOffer");

        // A buyer is registered by the company that brought them, which is what makes "whose buyer is this" answerable
        // before an offer can name one.
        company.MapPost("/{id:guid}/enquiries", async (Guid id, EnquiryRequest request, ClaimsPrincipal principal,
            TenantContext tenant, LeadClaimBook enquiries, CancellationToken ct) =>
        {
            var name = (request.BuyerName ?? string.Empty).Trim();
            if (name.Length == 0) return ApiResults.BadRequest("buyerName is required.");

            var outcome = await enquiries.RegisterAsync(tenant.TenantId, id, null, name, request.BuyerPhone,
                request.BuyerEmail, DateTimeOffset.UtcNow, ct);
            if (!outcome.Ok) return OwnerUnitEndpoints.Refused(outcome.Refusal!);

            var enquiry = outcome.Value!;
            return Results.Created($"/api/units/{id}/enquiries/{enquiry.Id}", new
            {
                id = enquiry.Id,
                unitId = enquiry.UnitId,
                buyerName = enquiry.BuyerName,
                isFirstForBuyer = enquiry.IsFirstForBuyer,
                registeredAt = enquiry.RegisteredAt
            });
        })
        .WithName("CompanyRegisterEnquiry");

        company.MapPost("/{id:guid}/price-requests", async (Guid id, CompanyPriceRequest request,
            ClaimsPrincipal principal, TenantContext tenant, PriceBook prices, CancellationToken ct) =>
        {
            if (!Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
                return ApiResults.Forbidden();

            var outcome = await prices.RequestAsync(tenant.TenantId, userId, id, request.Price, request.Note,
                DateTimeOffset.UtcNow, ct);
            if (!outcome.Ok) return OwnerUnitEndpoints.Refused(outcome.Refusal!);

            var ask = outcome.Value!;
            return Results.Created($"/api/units/{id}/price-requests/{ask.Id}", new
            {
                id = ask.Id,
                unitId = ask.UnitId,
                proposedPrice = ask.ProposedPrice,
                status = ask.Status.ToString(),
                requestedAt = ask.RequestedAt
            });
        })
        .WithName("CompanyRequestPriceChange");

        company.MapGet("/{id:guid}/offers", async (Guid id, TenantContext tenant, OfferBook offers,
            CancellationToken ct) =>
        {
            var visible = await offers.ForCompanyAsync(tenant.TenantId, id, DateTimeOffset.UtcNow, ct);
            return Results.Ok(visible);
        })
        .WithName("CompanyListOffers");

        // The one question a company screen asks before it draws a publish button, answered by the same rule the sweep
        // and the listing gate use, so the button and the refusal can never disagree.
        company.MapGet("/{id:guid}/publish-check", async (Guid id, TenantContext tenant, UnitRegister register,
            CancellationToken ct) =>
        {
            var now = DateTimeOffset.UtcNow;
            var view = await register.ForCompanyAsync(tenant.TenantId, id, now, ct);
            if (view is null) return ApiResults.NotFound("That unit is not open to you.");

            var mayPublish = await register.MayPublishAsync(tenant.TenantId, id, now, ct);
            return Results.Ok(new
            {
                mayPublish,
                reason = mayPublish
                    ? "An appointment to this unit is live, so a listing for it may be published."
                    : "A unit is published while an appointment to it is live.",
                appointmentEndsOn = view.AppointmentEndsOn,
                askingPrice = view.AskingPrice
            });
        })
        .WithName("CompanyPublishCheck");

        return app;
    }
}
