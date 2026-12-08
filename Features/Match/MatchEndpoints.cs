using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Match;

public sealed record MatchItemDto(
    Guid PropertyId, string Title, string Type, decimal Price, string Currency, int Bedrooms, double AreaSqm,
    string City, string District, Guid? ProjectId, string? ProjectName, string? ProjectOwnerName,
    DateOnly? DeliveryDate, string Status);

public sealed record LocationRangeDto(string City, int Count, decimal From, decimal To);

/// <summary>
/// Answers "what exists here, and what does it cost" for the site assistant. Every number it returns comes
/// from published stock; the assistant never computes or invents a price of its own.
/// </summary>
internal sealed record StockRow(
    Guid Id, string Title, PropertyType Type, decimal Price, string Currency, int Bedrooms, double AreaSqm,
    string City, string District, ListingStatus Status, Guid? ProjectId, string? ProjectName,
    string? ProjectOwner, DateOnly? Delivery);

public static class MatchEndpoints
{
    public static IEndpointRouteBuilder MapMatchEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/match", async (
            string? location, decimal? budget, int? beds, string? readiness,
            AppDbContext db, CancellationToken ct) =>
        {
            var errors = new FieldErrors()
                .Range("budget", budget, RuleSet.BudgetMin, RuleSet.BudgetMax)
                .Custom("beds", beds is < 0 or > 20, "beds must be between 0 and 20.")
                .Custom("readiness", readiness is not null && readiness is not ("ready" or "offplan"), "readiness must be ready or offplan.");
            if (budget is null) errors = new FieldErrors()
                .Custom("beds", beds is < 0 or > 20, "beds must be between 0 and 20.")
                .Custom("readiness", readiness is not null && readiness is not ("ready" or "offplan"), "readiness must be ready or offplan.");
            if (errors.Any) return errors.Problem();

            var stock = await db.Properties.AsNoTracking()
                .Where(p => p.IsPublished)
                .Include(p => p.Project).ThenInclude(project => project!.Owner)
                .Select(p => new StockRow(
                    p.Id, p.Title, p.Type, p.Price, p.Currency, p.Bedrooms, p.AreaSqm, p.City, p.District, p.Status,
                    p.ProjectId, p.Project != null ? p.Project.Name : null,
                    p.Project != null && p.Project.Owner != null ? p.Project.Owner.FullName : null,
                    p.Project != null ? p.Project.CompletionDate : null))
                .ToListAsync(ct);

            var locations = stock
                .GroupBy(p => p.City, StringComparer.OrdinalIgnoreCase)
                .Select(g => new LocationRangeDto(g.Key, g.Count(), g.Min(p => p.Price), g.Max(p => p.Price)))
                .OrderByDescending(l => l.Count)
                .ToList();

            var inLocation = string.IsNullOrWhiteSpace(location)
                ? stock
                : stock.Where(p =>
                    p.City.Contains(location, StringComparison.OrdinalIgnoreCase) ||
                    p.District.Contains(location, StringComparison.OrdinalIgnoreCase) ||
                    (p.ProjectName?.Contains(location, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();

            var filtered = inLocation
                .Where(p => beds is null || p.Bedrooms >= beds)
                .Where(p => readiness switch
                {
                    "ready" => p.Status == ListingStatus.Available || p.Status == ListingStatus.Reserved,
                    "offplan" => p.Status == ListingStatus.OffPlan,
                    _ => true
                })
                .ToList();

            // Within 5% of the stated budget counts as a fit; anything else is offered only as the nearest alternative.
            var fits = budget is null
                ? filtered.OrderBy(p => p.Price).Take(3).ToList()
                : filtered.Where(p => p.Price <= budget * 1.05m).OrderByDescending(p => p.Price).Take(3).ToList();

            var nearest = budget is null || fits.Count > 0
                ? null
                : filtered.OrderBy(p => Math.Abs(p.Price - budget.Value)).FirstOrDefault();

            static MatchItemDto ToDto(StockRow p) => new(
                p.Id, p.Title, p.Type.ToString(), p.Price, p.Currency, p.Bedrooms, p.AreaSqm, p.City, p.District,
                p.ProjectId, p.ProjectName, p.ProjectOwner, p.Delivery, p.Status.ToString());

            return Results.Ok(new
            {
                location,
                budget,
                locations,
                matches = fits.Select(p => ToDto(p)).ToList(),
                nearest = nearest is null ? null : ToDto(nearest),
                nearestGapPercent = nearest is null || budget is null or 0
                    ? (decimal?)null
                    : Math.Round((nearest.Price - budget.Value) / budget.Value * 100m, 1),
                note = fits.Count == 0 && nearest is null ? "Nothing in this selection right now." : null
            });
        })
        .AllowAnonymous()
        .WithName("MatchStock");

        return app;
    }
}
