using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Features.Permissions;
using Enhance.Api.Features.Teams;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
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

/// <summary>
/// One bucket of the enquiry chart. <paramref name="Period"/> is the bucket's own label: <c>2026-12-10</c> for a day,
/// <c>2026-W50</c> for a week, <c>2026-12</c> for a month. <paramref name="Leads"/> counts enquiries created in the
/// bucket, <paramref name="Closed"/> the ones closed in it, and <paramref name="ClosedValue"/> the money on contracts
/// signed in it - the same three readings at every grain, so a day, a week and a month cannot tell different stories.
/// </summary>
public sealed record SeriesPointDto(string Period, int Leads, int Closed, decimal ClosedValue);

/// <summary>
/// The chart's three series. A day and a week are a fixed window with every bucket present, so a quiet day is a zero
/// and not a gap: the last 90 days and the last 12 weeks. The month series is the months the workspace has records in.
/// </summary>
public sealed record ReportSeriesDto(IReadOnlyList<SeriesPointDto> Daily, IReadOnlyList<SeriesPointDto> Weekly,
    IReadOnlyList<SeriesPointDto> Monthly);

/// <summary>
/// One team's numbers beside the others, for the admin's dashboard. It answers "which team is working" without
/// opening each team: the units they work, the enquiries they own, how many closed, and the value signed.
/// </summary>
public sealed record TeamComparisonDto(Guid Id, string Name, string? Manager, int Units, int Leads, int Closed,
    decimal ClosedValue);

public sealed record ReportsDto(IReadOnlyList<ReportKpi> Kpis, IReadOnlyList<PropertyPerformanceDto> BestSelling,
    IReadOnlyList<PropertyPerformanceDto> WorstSelling, IReadOnlyList<UserPerformanceDto> TopUsers,
    IReadOnlyList<UserPerformanceDto> Leaderboard, IReadOnlyList<MonthPointDto> Monthly,
    IReadOnlyList<StatusCountDto> LeadsByStatus, IReadOnlyList<MapPointDto> Map, string Scope = "workspace",
    ReportSeriesDto? Series = null, IReadOnlyList<TeamComparisonDto>? Teams = null);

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
        {
            var access = await TeamScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();
            return Results.Ok(await BuildAsync(db, access, ct));
        })
        .WithName("GetReports");

        // A broker's own numbers, in the same shape as the team report: their listings, their enquiries, their row on
        // the board. The team's set above stays a Manager's read; this is the screen a broker keeps.
        app.MapGroup("/admin/reports/mine").WithTags("Admin: Reports")
            .RequireAuthorization("Staff")
            .RequireComponent(ComponentRegistry.AdminReportsMine)
            .MapGet("/", async (AppDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
            {
                var access = await TeamScope.ResolveAsync(db, principal, ct);
                if (access is null) return ApiResults.Forbidden();
                return Results.Ok(await BuildAsync(db, access, ct));
            })
            .WithName("GetMyReports");


        return app;
    }

        /// <summary>
        /// The report set, scoped by the caller's team rather than by their role. A broker reads their own book, a
        /// manager reads the team they run, an admin reads the workspace - all three from the resolver the calendar,
        /// the viewings list, the enquiry board and the contract desk already ask, so a number here and a row there
        /// cannot disagree about who owns what. The reader's own row on the leaderboard is the row the figures beside
        /// it are read back off, so one payload never says "8 properties" over a row that says none.
        /// </summary>
        private static async Task<ReportsDto> BuildAsync(AppDbContext db, TeamAccess access, CancellationToken ct)
        {
            var viewer = access.ViewerId;
            // "mine" is the broker's own book, and the only answer for anybody the boundary leaves with nobody but
            // themselves. "team" is a manager's, "workspace" the admin's. Both report routes scope the caller the same
            // way; they differ in who may open them, not in what the boundary is.
            var scope = !access.SeesMoreThanSelf ? "mine" : access.SeesAll ? "workspace" : "team";

            var propertyQuery = db.Properties.AsNoTracking().Include(p => p.Leads).Include(p => p.Agent).AsQueryable();
            // "The units that person works": the units they are the agent on.
            if (scope != "workspace")
            {
                var unitsOf = scope == "team" ? access.VisibleUserIds : new HashSet<Guid> { viewer };
                propertyQuery = propertyQuery.Where(p => p.AgentId != null && unitsOf.Contains(p.AgentId.Value));
            }
            var properties = await propertyQuery.ToListAsync(ct);

            var leadQuery = db.Leads.AsNoTracking().AsQueryable();
            if (scope == "mine")
            {
                leadQuery = leadQuery.Where(l => l.OwnerId == viewer);
            }
            else if (scope == "team")
            {
                // A manager's pipeline is the board they hand work out from: the team's enquiries plus the ones nobody
                // has picked up yet on the units the team works.
                var members = access.VisibleUserIds;
                var units = access.ManagedMemberIds;
                leadQuery = leadQuery.Where(l =>
                    (l.OwnerId != null && members.Contains(l.OwnerId.Value))
                    || (l.OwnerId == null && l.Property != null && l.Property.AgentId != null &&
                        units.Contains(l.Property.AgentId.Value)));
            }
            var leads = await leadQuery.ToListAsync(ct);

            var userQuery = db.Users.AsNoTracking().AsQueryable();
            if (scope != "workspace")
            {
                var visible = scope == "team" ? access.VisibleUserIds : new HashSet<Guid> { viewer };
                userQuery = userQuery.Where(u => visible.Contains(u.Id));
            }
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
            var readerRow = perUser.FirstOrDefault(u => u.Id == viewer);
            var readerProperties = scope == "mine" && readerRow is not null ? readerRow.Properties : properties.Count;
            // The published units in the reader's own scope, from the same set the rest of the report is built on.
            var readerPublished = scope == "mine"
                ? published.Count(p => properties.Any(unit => unit.Id == p.Id && unit.AgentId == viewer))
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
            // which is not a number about their work. On a team's report the same row is the team's size.
            if (scope != "mine")
                kpis.Add(new("users", "Team", users.Count.ToString(), $"{users.Count(u => u.IsActive)} active"));

            // The money a period closed is the contracts signed in it, which carry the date they were signed. Adding up
            // every sold unit in the workspace put the same total against every month, so the chart could not move.
            var signedQuery = db.Contracts.AsNoTracking().Where(c => c.Status == ContractStatus.Signed);
            if (scope == "mine")
            {
                signedQuery = signedQuery.Where(c => c.OwnerId == viewer);
            }
            else if (scope == "team")
            {
                var members = access.VisibleUserIds;
                signedQuery = signedQuery.Where(c => c.OwnerId != null && members.Contains(c.OwnerId.Value));
            }
            var signed = await signedQuery.Select(c => new { c.OwnerId, c.IssueDate, c.TotalAmount }).ToListAsync(ct);

            var months = leads.Select(l => new DateTimeOffset(l.CreatedAt.Year, l.CreatedAt.Month, 1, 0, 0, 0, TimeSpan.Zero))
                .Concat(leads.Where(l => l.ClosedAt is not null).Select(l => new DateTimeOffset(
                    l.ClosedAt!.Value.Year, l.ClosedAt!.Value.Month, 1, 0, 0, 0, TimeSpan.Zero)))
                .Concat(signed.Select(c => new DateTimeOffset(c.IssueDate.Year, c.IssueDate.Month, 1, 0, 0, 0, TimeSpan.Zero)))
                .Distinct().OrderBy(month => month).TakeLast(6).ToList();

            // Closed is when the enquiry closed, created is when it arrived, and the value is what was signed in the
            // period - the same three readings at every grain, so a day, a week and a month cannot tell different
            // stories about the same enquiry.
            var monthly = months
                .Select(month => new MonthPointDto(month.ToString("yyyy-MM"),
                    leads.Count(l => l.CreatedAt.Year == month.Year && l.CreatedAt.Month == month.Month),
                    leads.Count(l => l.ClosedAt is { } closedAt && closedAt.Year == month.Year &&
                        closedAt.Month == month.Month),
                    signed.Where(c => c.IssueDate.Year == month.Year && c.IssueDate.Month == month.Month)
                        .Sum(c => c.TotalAmount)))
                .ToList();

            // A day and a week are a window with every bucket present, so a quiet day is a zero and not a gap: the
            // last 90 days and the last 12 weeks, ending today.
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var daily = Enumerable.Range(0, 90).Select(offset => today.AddDays(offset - 89))
                .Select(day => new SeriesPointDto(day.ToString("yyyy-MM-dd"),
                    leads.Count(l => OnDay(l.CreatedAt, day)),
                    leads.Count(l => l.ClosedAt is { } closedAt && OnDay(closedAt, day)),
                    signed.Where(c => c.IssueDate == day).Sum(c => c.TotalAmount)))
                .ToList();

            var thisWeek = StartOfWeek(today);
            var weekly = Enumerable.Range(0, 12).Select(offset => thisWeek.AddDays(-7 * (11 - offset)))
                .Select(start =>
                {
                    var end = start.AddDays(6);
                    var monday = start.ToDateTime(TimeOnly.MinValue);
                    return new SeriesPointDto(
                        $"{ISOWeek.GetYear(monday)}-W{ISOWeek.GetWeekOfYear(monday):00}",
                        leads.Count(l => WithinDays(l.CreatedAt, start, end)),
                        leads.Count(l => l.ClosedAt is { } closedAt && WithinDays(closedAt, start, end)),
                        signed.Where(c => c.IssueDate >= start && c.IssueDate <= end).Sum(c => c.TotalAmount));
                })
                .ToList();

            var series = new ReportSeriesDto(daily, weekly,
                monthly.Select(point => new SeriesPointDto(point.Month, point.Leads, point.Closed, point.ClosedValue))
                    .ToList());

            var byStatus = Enum.GetValues<LeadStatus>()
                .Select(s => new StatusCountDto(s.ToString(), leads.Count(l => l.Status == s))).ToList();

            // Which team is working: one row per team, for the caller who sees the whole workspace. A manager's own
            // report is already their team, and a comparison of one team says nothing.
            var teams = new List<TeamComparisonDto>();
            if (access.SeesAll)
            {
                var teamRows = await db.Teams.AsNoTracking().Where(team => team.IsActive)
                    .Select(team => new { team.Id, team.Name, team.ManagerUserId }).ToListAsync(ct);
                if (teamRows.Count > 0)
                {
                    var byTeam = users.Where(u => u.TeamId is not null)
                        .GroupBy(u => u.TeamId!.Value)
                        .ToDictionary(group => group.Key, group => group.Select(u => u.Id).ToHashSet());
                    foreach (var team in teamRows)
                    {
                        var members = byTeam.TryGetValue(team.Id, out var found) ? found : new HashSet<Guid>();
                        var teamLeads = leads.Where(l => l.OwnerId is { } owner && members.Contains(owner)).ToList();
                        teams.Add(new TeamComparisonDto(team.Id, team.Name,
                            team.ManagerUserId is { } manager
                                ? users.FirstOrDefault(u => u.Id == manager)?.FullName
                                : null,
                            properties.Count(p => p.AgentId is { } agent && members.Contains(agent)),
                            teamLeads.Count,
                            teamLeads.Count(l => l.Status == LeadStatus.Closed),
                            signed.Where(c => c.OwnerId is { } owner && members.Contains(owner))
                                .Sum(c => c.TotalAmount)));
                    }
                }
            }

            var map = new List<MapPointDto>();
            // The projects the company is building are the workspace's inventory, not one broker's, so their points sit
            // on the aggregate map only; a broker's map carries the units they work.
            if (scope != "mine")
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

            return new ReportsDto(kpis, best, worst, topUsers, leaderboard, monthly, byStatus, map, scope, series, teams);
        }

        private static bool OnDay(DateTimeOffset at, DateOnly day) =>
            DateOnly.FromDateTime(at.UtcDateTime) == day;

        private static bool WithinDays(DateTimeOffset at, DateOnly start, DateOnly end)
        {
            var day = DateOnly.FromDateTime(at.UtcDateTime);
            return day >= start && day <= end;
        }

        private static DateOnly StartOfWeek(DateOnly day)
        {
            var date = day.ToDateTime(TimeOnly.MinValue);
            return DateOnly.FromDateTime(ISOWeek.ToDateTime(ISOWeek.GetYear(date), ISOWeek.GetWeekOfYear(date),
                DayOfWeek.Monday));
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
