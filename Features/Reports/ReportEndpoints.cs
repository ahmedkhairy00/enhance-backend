using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Reports;

public sealed record ReportKpi(string Key, string Label, string Value, string? Hint);
public sealed record PropertyPerformanceDto(Guid Id, string Title, string City, string Status, decimal Price,
    string Currency, int Leads, int ClosedLeads, string? Agent);
public sealed record UserPerformanceDto(Guid Id, string Name, string? Email, string Role, int Properties,
    int Leads, int ClosedLeads, decimal ClosedValue, int Score);
public sealed record MonthPointDto(string Month, int Leads, int Closed, decimal ClosedValue);
public sealed record StatusCountDto(string Status, int Count);
public sealed record ReportsDto(IReadOnlyList<ReportKpi> Kpis, IReadOnlyList<PropertyPerformanceDto> BestSelling,
    IReadOnlyList<PropertyPerformanceDto> WorstSelling, IReadOnlyList<UserPerformanceDto> TopUsers,
    IReadOnlyList<UserPerformanceDto> Leaderboard, IReadOnlyList<MonthPointDto> Monthly,
    IReadOnlyList<StatusCountDto> LeadsByStatus);

public static class ReportEndpoints
{
    public static IEndpointRouteBuilder MapReportEndpoints(this IEndpointRouteBuilder app)
    {
        var reports = app.MapGroup("/admin/reports").WithTags("Admin: Reports").RequireAuthorization("Manager");

        reports.MapGet("/", async (AppDbContext db, CancellationToken ct) =>
        {
            var properties = await db.Properties.AsNoTracking()
                .Include(p => p.Leads).Include(p => p.Agent).ToListAsync(ct);
            var leads = await db.Leads.AsNoTracking().ToListAsync(ct);
            var users = await db.Users.AsNoTracking().ToListAsync(ct);
            var userRoles = await db.UserRoles.AsNoTracking().ToListAsync(ct);
            var roles = await db.Roles.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Name ?? string.Empty, ct);

            string RoleOf(Guid userId)
            {
                var roleId = userRoles.Where(ur => ur.UserId == userId).Select(ur => ur.RoleId).FirstOrDefault();
                return roles.TryGetValue(roleId, out var name) ? name : "Customer";
            }

            var performance = properties.Select(p => new PropertyPerformanceDto(
                p.Id, p.Title, p.City, p.Status.ToString(), p.Price, p.Currency,
                p.Leads.Count, p.Leads.Count(l => l.Status == LeadStatus.Closed), p.Agent?.FullName)).ToList();

            var published = performance.Where(p => p.Status is "Available" or "Reserved" or "OffPlan" or "Sold").ToList();
            var best = published.OrderByDescending(p => p.Leads).ThenByDescending(p => p.Price).Take(5).ToList();
            var worst = published.OrderBy(p => p.Leads).ThenBy(p => p.Price).Take(5).ToList();

            var perUser = users.Select(u =>
            {
                var mine = properties.Where(p => p.AgentId == u.Id).ToList();
                var myLeads = mine.SelectMany(p => p.Leads).ToList();
                var closed = myLeads.Where(l => l.Status == LeadStatus.Closed).ToList();
                var closedValue = mine.Where(p => p.Status == ListingStatus.Sold).Sum(p => p.Price);
                return new UserPerformanceDto(u.Id, u.FullName, u.Email, RoleOf(u.Id), mine.Count,
                    myLeads.Count, closed.Count, closedValue, mine.Count * 3 + myLeads.Count * 2 + closed.Count * 5);
            }).ToList();

            var leaderboard = perUser.Where(u => u.Role is "Sales" or "Manager" or "Admin")
                .OrderByDescending(u => u.ClosedValue).ThenByDescending(u => u.ClosedLeads).Take(10).ToList();
            var topUsers = perUser.OrderByDescending(u => u.Score).Take(5).ToList();

            var soldValue = properties.Where(p => p.Status == ListingStatus.Sold).Sum(p => p.Price);
            var pipelineValue = properties.Where(p => p.Status == ListingStatus.Available).Sum(p => p.Price);
            var closedLeads = leads.Count(l => l.Status == LeadStatus.Closed);
            var conversion = leads.Count == 0 ? 0 : Math.Round(closedLeads * 100.0 / leads.Count, 1);

            var kpis = new List<ReportKpi>
            {
                new("soldValue", "Sold value", soldValue.ToString("N0"), "Sum of properties marked sold"),
                new("pipelineValue", "Available pipeline", pipelineValue.ToString("N0"), "Sum of available listings"),
                new("leads", "Enquiries", leads.Count.ToString(), $"{leads.Count(l => l.Status == LeadStatus.New)} new"),
                new("conversion", "Enquiry to closed", $"{conversion}%", $"{closedLeads} closed"),
                new("properties", "Properties", properties.Count.ToString(), $"{published.Count} published"),
                new("avgPrice", "Average price", (published.Count == 0 ? 0 : published.Average(p => p.Price)).ToString("N0"), "Published listings"),
                new("users", "Team", users.Count.ToString(), $"{users.Count(u => u.IsActive)} active")
            };

            var monthly = leads
                .GroupBy(l => new DateTimeOffset(l.CreatedAt.Year, l.CreatedAt.Month, 1, 0, 0, 0, TimeSpan.Zero))
                .OrderBy(g => g.Key).TakeLast(6)
                .Select(g => new MonthPointDto(g.Key.ToString("yyyy-MM"), g.Count(),
                    g.Count(l => l.Status == LeadStatus.Closed),
                    properties.Where(p => p.Status == ListingStatus.Sold).Sum(p => p.Price)))
                .ToList();

            var byStatus = Enum.GetValues<LeadStatus>()
                .Select(s => new StatusCountDto(s.ToString(), leads.Count(l => l.Status == s))).ToList();

            return Results.Ok(new ReportsDto(kpis, best, worst, topUsers, leaderboard, monthly, byStatus));
        })
        .WithName("GetReports");

        return app;
    }
}
