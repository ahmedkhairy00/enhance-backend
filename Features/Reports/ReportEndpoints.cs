using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Features.Permissions;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace Enhance.Api.Features.Reports;

public sealed record ReportKpi(string Key, string Label, string Value, string? Hint);
public sealed record PropertyPerformanceDto(Guid Id, string Title, string City, string Status, decimal Price,
    string Currency, int Leads, int ClosedLeads, string? Agent);
/// <summary>
/// One person's row. <paramref name="Projects"/> counts the developments their units belong to, so a row says what
/// they work on as well as how much: a broker on four units in two compounds is not the same as one on four
/// standalone villas, and the screen had no way to tell them apart.
/// </summary>
public sealed record UserPerformanceDto(Guid Id, string Name, string? Email, string Role, int Properties,
    int Projects, int Leads, int ClosedLeads, decimal ClosedValue, int Score);
public sealed record MonthPointDto(string Month, int Leads, int Closed, decimal ClosedValue);
public sealed record StatusCountDto(string Status, int Count);
/// <summary>A point on the back office map. <paramref name="IsExact"/> is false when the record has no
/// coordinates of its own and the point is its district centre, so the screen can say which is which.</summary>
public sealed record MapPointDto(Guid Id, string Kind, string Name, string City, string? District, string Slug,
    double Lat, double Lng, bool IsExact, string Status, decimal Price, string Currency);

public sealed record ReportsDto(IReadOnlyList<ReportKpi> Kpis, IReadOnlyList<PropertyPerformanceDto> BestSelling,
    IReadOnlyList<PropertyPerformanceDto> WorstSelling, IReadOnlyList<UserPerformanceDto> TopUsers,
    IReadOnlyList<UserPerformanceDto> Leaderboard, IReadOnlyList<MonthPointDto> Monthly,
    IReadOnlyList<StatusCountDto> LeadsByStatus, IReadOnlyList<MapPointDto> Map, string Scope = "workspace");

public static class ReportEndpoints
{
    public static IEndpointRouteBuilder MapReportEndpoints(this IEndpointRouteBuilder app)
    {
        // Every role that can open the dashboard may read these numbers, scoped the same way the overview is: an
        // admin or a manager sees the workspace, a salesperson or an editor sees their own book and only their own
        // row on the leaderboard.
        // The report set is the whole team's numbers - sold value, the pipeline, the leaderboard, who is busiest - so
        // it is a Manager's read, not a broker's. A person's own book is a different report on a different route.
        var reports = app.MapGroup("/admin/reports").WithTags("Admin: Reports")
            .RequireAuthorization("Manager")
            .RequireComponent("admin.reports");

        reports.MapGet("/", async (AppDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
            Results.Ok(await BuildAsync(db, principal, ct)))
        .WithName("GetReports");

        // A broker's own numbers, in the same shape as the team report: their listings, their enquiries, their row on
        // the board. The team's set above stays a Manager's read; this is the screen a broker keeps.
        app.MapGroup("/admin/reports/mine").WithTags("Admin: Reports")
            .RequireAuthorization("Staff")
            .RequireComponent(ComponentRegistry.AdminReportsMine)
            .MapGet("/", async (AppDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
                Results.Ok(await BuildAsync(db, principal, ct)))
            .WithName("GetMyReports");


        return app;
    }

        /// <summary>
        /// The report set, scoped by the caller's role rather than by the route: a broker reads their own book, a
        /// manager reads everyone under them, an admin reads everybody. There is no manager hierarchy in the model
        /// yet, so a manager's team is the workspace and the two aggregate scopes hold the same numbers today; the
        /// scope is still computed from the role, so a hierarchy can narrow a manager's without changing this shape.
        /// </summary>
        private static async Task<ReportsDto> BuildAsync(AppDbContext db, ClaimsPrincipal principal,
            CancellationToken ct)
        {
            var own = !(principal.IsInRole("Admin") || principal.IsInRole("Manager"));
            var me = Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var parsed) ? parsed : Guid.Empty;

            var propertyQuery = db.Properties.AsNoTracking().Include(p => p.Leads).Include(p => p.Agent).AsQueryable();
            // "The units that user works": the units they are the agent on, and the enquiries they own.
            if (own) propertyQuery = propertyQuery.Where(p => p.AgentId == me);
            var properties = await propertyQuery.ToListAsync(ct);

            var leadQuery = db.Leads.AsNoTracking().AsQueryable();
            if (own) leadQuery = leadQuery.Where(l => l.OwnerId == me);
            var leads = await leadQuery.ToListAsync(ct);

            var userQuery = db.Users.AsNoTracking().AsQueryable();
            if (own) userQuery = userQuery.Where(u => u.Id == me);
            var users = await userQuery.ToListAsync(ct);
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
                var projects = mine.Where(p => p.ProjectId is not null).Select(p => p.ProjectId!.Value).Distinct().Count();
                return new UserPerformanceDto(u.Id, u.FullName, u.Email, RoleOf(u.Id), mine.Count, projects,
                    myLeads.Count, closed.Count, closedValue, mine.Count * 3 + myLeads.Count * 2 + closed.Count * 5);
            }).ToList();

            var leaderboard = perUser.Where(u => u.Role is "Sales" or "Manager" or "Admin")
                .OrderByDescending(u => u.ClosedValue).ThenByDescending(u => u.ClosedLeads).Take(10).ToList();
            var topUsers = perUser.OrderByDescending(u => u.Score).Take(5).ToList();

            var soldValue = properties.Where(p => p.Status == ListingStatus.Sold).Sum(p => p.Price);
            var pipelineValue = properties.Where(p => p.Status == ListingStatus.Available).Sum(p => p.Price);
            var closedLeads = leads.Count(l => l.Status == LeadStatus.Closed);
            var conversion = leads.Count == 0 ? 0 : Math.Round(closedLeads * 100.0 / leads.Count, 1);

            // One person's own report says one number for their units. The row the leaderboard shows is built from the
            // same set, and the figure beside it is read back off that row, so a screen cannot show "8 properties"
            // over a row that says the person works on none.
            var readerRow = perUser.FirstOrDefault(u => u.Id == me);
            var readerProperties = own && readerRow is not null ? readerRow.Properties : properties.Count;
            // The published units in the reader's own scope, from the same set the rest of the report is built on.
            var readerPublished = own
                ? published.Count(p => properties.Any(unit => unit.Id == p.Id && unit.AgentId == me))
                : published.Count;

            var kpis = new List<ReportKpi>
            {
                new("soldValue", "Sold value", soldValue.ToString("N0"), "Sum of properties marked sold"),
                new("pipelineValue", "Available pipeline", pipelineValue.ToString("N0"), "Sum of available listings"),
                new("leads", "Enquiries", leads.Count.ToString(), $"{leads.Count(l => l.Status == LeadStatus.New)} new"),
                new("conversion", "Enquiry to closed", $"{conversion}%", $"{closedLeads} closed"),
                new("properties", "Properties", readerProperties.ToString(), $"{readerPublished} published"),
                new("avgPrice", "Average price", (published.Count == 0 ? 0 : published.Average(p => p.Price)).ToString("N0"), "Published listings")
            };
            // A person's own report is their own book: a headcount beside it counted the reader as "1, 0 active",
            // which is not a number about their work. The team row belongs to the team's report.
            if (!own)
                kpis.Add(new("users", "Team", users.Count.ToString(), $"{users.Count(u => u.IsActive)} active"));

            // The money a month closed is the contracts signed in it, which carry the date they were signed. Adding up
            // every sold unit in the workspace put the same total against every month, so the chart could not move.
            var signedQuery = db.Contracts.AsNoTracking().Where(c => c.Status == ContractStatus.Signed);
            if (own) signedQuery = signedQuery.Where(c => c.OwnerId == me);
            var signed = await signedQuery.Select(c => new { c.IssueDate, c.TotalAmount }).ToListAsync(ct);

            var months = leads.Select(l => new DateTimeOffset(l.CreatedAt.Year, l.CreatedAt.Month, 1, 0, 0, 0, TimeSpan.Zero))
                .Concat(signed.Select(c => new DateTimeOffset(c.IssueDate.Year, c.IssueDate.Month, 1, 0, 0, 0, TimeSpan.Zero)))
                .Distinct().OrderBy(month => month).TakeLast(6).ToList();

            var monthly = months
                .Select(month =>
                {
                    var inMonth = leads.Where(l => l.CreatedAt.Year == month.Year && l.CreatedAt.Month == month.Month).ToList();
                    return new MonthPointDto(month.ToString("yyyy-MM"), inMonth.Count,
                        inMonth.Count(l => l.Status == LeadStatus.Closed),
                        signed.Where(c => c.IssueDate.Year == month.Year && c.IssueDate.Month == month.Month)
                            .Sum(c => c.TotalAmount));
                })
                .ToList();

            var byStatus = Enum.GetValues<LeadStatus>()
                .Select(s => new StatusCountDto(s.ToString(), leads.Count(l => l.Status == s))).ToList();

            var map = new List<MapPointDto>();
            // The projects the company is building are the workspace's inventory, not one broker's, so their points sit
            // on the aggregate map only; a broker's map carries the units they work.
            if (!own)
            {
                var projects = await db.Projects.AsNoTracking().ToListAsync(ct);
                foreach (var project in projects)
                {
                    var point = MapPoints.Resolve(project.City, project.District, project.Latitude, project.Longitude);
                    if (point is null) continue;
                    map.Add(new MapPointDto(project.Id, "project", project.Name, project.City, project.District, project.Slug,
                        point.Value.Lat, point.Value.Lng, point.Value.IsExact, project.Status.ToString(), 0m, "EGP"));
                }
            }
            foreach (var property in properties)
            {
                var point = MapPoints.Resolve(property.City, property.District, property.Latitude, property.Longitude);
                if (point is null) continue;
                map.Add(new MapPointDto(property.Id, "property", property.Title, property.City, property.District, property.Slug,
                    point.Value.Lat, point.Value.Lng, point.Value.IsExact, property.Status.ToString(), property.Price, property.Currency));
            }

            return new ReportsDto(kpis, best, worst, topUsers, leaderboard, monthly, byStatus, map,
                own ? "mine" : "workspace");
        }

}


/// <summary>
/// Where a record sits on the map. The record's own coordinates win; without them the point is the centre of
/// its district, and the caller is told that it is not exact. Nothing is placed when the place is unknown.
/// </summary>
public static class MapPoints
{
    private static readonly Dictionary<string, (double Lat, double Lng)> Centres = new(StringComparer.OrdinalIgnoreCase)
    {
        ["new cairo"] = (30.0285, 31.4720),
        ["fifth settlement"] = (30.0285, 31.4720),
        ["north coast"] = (31.0980, 27.6520),
        ["sidi heneish"] = (31.0980, 27.6520),
        ["sheikh zayed"] = (30.0110, 30.9430),
        ["zayed 2000"] = (30.0110, 30.9430),
        ["6th of october"] = (29.9697, 30.9445),
        ["cairo"] = (30.0444, 31.2357),
        ["giza"] = (30.0131, 31.2089),
        ["alexandria"] = (31.2001, 29.9187),
        ["ain sokhna"] = (29.6000, 32.3300),
        ["new capital"] = (30.0100, 31.7500),
        ["maadi"] = (29.9600, 31.2600),
        ["heliopolis"] = (30.1000, 31.3400),
        ["zamalek"] = (30.0600, 31.2200),
        ["nasr city"] = (30.0600, 31.3400)
    };

    public static (double Lat, double Lng, bool IsExact)? Resolve(string city, string? district, double? lat, double? lng)
    {
        if (lat is not null && lng is not null && (lat != 0 || lng != 0)) return (lat.Value, lng.Value, true);
        if (district is not null && Centres.TryGetValue(district.Trim(), out var byDistrict)) return (byDistrict.Lat, byDistrict.Lng, false);
        if (Centres.TryGetValue(city.Trim(), out var byCity)) return (byCity.Lat, byCity.Lng, false);
        return null;
    }
}
