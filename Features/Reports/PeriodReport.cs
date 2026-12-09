using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Reports;

/// <summary>One row of a report: a person, a project or a unit, with the three numbers that matter about it.</summary>
public sealed record ReportLine(string Name, string? Detail, int Enquiries, int Closed, string Value);

/// <summary>
/// The numbers a workspace is sent for one closed period. Everything here is read at the moment the report is built,
/// so a report always says what the workspace held on the morning it went out.
/// </summary>
public sealed record PeriodReport(
    string Workspace,
    ReportPeriod Period,
    string PeriodLabel,
    string Range,
    int NewEnquiries,
    int ClosedInPeriod,
    int CohortClosed,
    double CloseRate,
    int SignedContracts,
    string SignedValue,
    int PublishedUnits,
    string PipelineValue,
    int PreviousNewEnquiries,
    int PreviousSignedContracts,
    string PreviousSignedValue,
    IReadOnlyList<ReportLine> Team,
    IReadOnlyList<ReportLine> Projects,
    IReadOnlyList<ReportLine> Units)
{
    public string Subject(string brand) => $"{brand} · {PeriodLabel}";
}

/// <summary>
/// Builds one period's report from the workspace's own records.
///
/// Two numbers are deliberately kept apart. "Closed in this period" counts the deals that closed during it, whenever
/// the enquiry first arrived, which is what a manager is judged on this month. "Close rate" is the cohort figure: of
/// the enquiries that arrived in this period, how many have closed since. Adding those two into one ratio would give
/// a number that is true of neither.
/// </summary>
public static class PeriodReportBuilder
{
    public static async Task<PeriodReport> BuildAsync(AppDbContext db, string workspace, ReportPeriod period, int startMonth,
        CancellationToken ct)
    {
        var startAt = AtStartOf(period.Start);
        var endAt = AtStartOf(period.End.AddDays(1));
        var previous = Previous(period);
        var previousStartAt = AtStartOf(previous.Start);
        var previousEndAt = AtStartOf(previous.End.AddDays(1));

        var leads = await db.Leads.AsNoTracking()
            .Where(l => l.Status != LeadStatus.Spam && l.CreatedAt >= startAt && l.CreatedAt < endAt)
            .Select(l => new LeadRow(l.Id, l.OwnerId, l.ProjectId, l.PropertyId, l.Status))
            .ToListAsync(ct);

        var closedInPeriod = await db.Leads.AsNoTracking()
            .Where(l => l.Status == LeadStatus.Closed && l.ClosedAt != null && l.ClosedAt >= startAt && l.ClosedAt < endAt)
            .Select(l => new LeadRow(l.Id, l.OwnerId, l.ProjectId, l.PropertyId, l.Status))
            .ToListAsync(ct);

        var contracts = await db.Contracts.AsNoTracking()
            .Where(c => c.Status == ContractStatus.Signed && c.IssueDate >= period.Start && c.IssueDate <= period.End)
            .Select(c => new ContractRow(c.OwnerId, c.TotalAmount, c.Currency))
            .ToListAsync(ct);

        var previousContracts = await db.Contracts.AsNoTracking()
            .Where(c => c.Status == ContractStatus.Signed && c.IssueDate >= previous.Start && c.IssueDate <= previous.End)
            .Select(c => new ContractRow(c.OwnerId, c.TotalAmount, c.Currency))
            .ToListAsync(ct);

        var previousLeads = await db.Leads.AsNoTracking()
            .CountAsync(l => l.Status != LeadStatus.Spam && l.CreatedAt >= previousStartAt && l.CreatedAt < previousEndAt, ct);

        var units = await db.Properties.AsNoTracking()
            .Where(p => p.IsPublished && p.Status != ListingStatus.Draft)
            .Select(p => new UnitRow(p.Id, p.Title, p.Status, p.Price, p.Currency))
            .ToListAsync(ct);

        var users = await db.Users.AsNoTracking()
            .Where(u => u.IsActive)
            .Select(u => new UserRow(u.Id, u.FullName, u.Email))
            .ToListAsync(ct);

        var projectNames = await db.Projects.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Name, ct);

        var cohortClosed = leads.Count(l => l.Status == LeadStatus.Closed);
        var closeRate = leads.Count == 0 ? 0 : Math.Round(cohortClosed * 100.0 / leads.Count, 1);

        var team = new List<ReportLine>();
        foreach (var user in users)
        {
            var mine = leads.Where(l => l.OwnerId == user.Id).ToList();
            var closed = closedInPeriod.Count(l => l.OwnerId == user.Id);
            var value = Money(contracts.Where(c => c.OwnerId == user.Id).Select(c => (c.Amount, c.Currency)));
            if (mine.Count == 0 && closed == 0 && value == "0") continue;
            team.Add(new ReportLine(user.FullName, user.Email, mine.Count, closed, value));
        }

        var projects = leads.Where(l => l.ProjectId is not null)
            .GroupBy(l => l.ProjectId!.Value)
            .Select(group => new ReportLine(
                projectNames.TryGetValue(group.Key, out var name) ? name : "A project",
                null,
                group.Count(),
                closedInPeriod.Count(l => l.ProjectId == group.Key),
                string.Empty))
            .OrderByDescending(line => line.Enquiries)
            .Take(6)
            .ToList();

        var unitTitles = units.ToDictionary(u => u.Id, u => u.Title);
        var unitLines = leads.Where(l => l.PropertyId is not null)
            .GroupBy(l => l.PropertyId!.Value)
            .Select(group => new ReportLine(
                unitTitles.TryGetValue(group.Key, out var title) ? title : "A unit",
                null,
                group.Count(),
                closedInPeriod.Count(l => l.PropertyId == group.Key),
                string.Empty))
            .OrderByDescending(line => line.Enquiries)
            .Take(6)
            .ToList();

        var published = units.Where(u => u.Status is ListingStatus.Available or ListingStatus.Reserved or ListingStatus.OffPlan).ToList();
        var pipeline = units.Where(u => u.Status == ListingStatus.Available).Select(u => (u.Price, u.Currency));

        return new PeriodReport(
            workspace,
            period,
            period.Label(startMonth),
            $"{period.Start:dd MMM yyyy} to {period.End:dd MMM yyyy}",
            leads.Count,
            closedInPeriod.Count,
            cohortClosed,
            closeRate,
            contracts.Count,
            Money(contracts.Select(c => (c.Amount, c.Currency))),
            published.Count,
            Money(pipeline),
            previousLeads,
            previousContracts.Count,
            Money(previousContracts.Select(c => (c.Amount, c.Currency))),
            team.OrderByDescending(line => line.Closed).ThenByDescending(line => line.Enquiries).Take(8).ToList(),
            projects,
            unitLines);
    }

    /// <summary>The period of the same kind immediately before this one.</summary>
    public static ReportPeriod Previous(ReportPeriod period) => period.Cadence switch
    {
        ReportCadence.Fortnight when period.Start.Day == 16 =>
            new(ReportCadence.Fortnight, new DateOnly(period.Start.Year, period.Start.Month, 1), period.Start.AddDays(-1)),
        ReportCadence.Fortnight =>
            new(ReportCadence.Fortnight, new DateOnly(period.Start.AddMonths(-1).Year, period.Start.AddMonths(-1).Month, 16),
                period.Start.AddDays(-1)),
        ReportCadence.Quarter => new(ReportCadence.Quarter, period.Start.AddMonths(-3), period.Start.AddDays(-1)),
        ReportCadence.MidYear => new(ReportCadence.MidYear, period.Start.AddMonths(-6), period.Start.AddDays(-1)),
        _ => new(ReportCadence.YearEnd, period.Start.AddYears(-1), period.Start.AddDays(-1))
    };

    private static DateTimeOffset AtStartOf(DateOnly day) => new(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

    /// <summary>
    /// Money as a reader wants it: grouped, with its currency, and never added across currencies. A workspace selling
    /// in EGP and AED gets both totals rather than one meaningless sum.
    /// </summary>
    public static string Money(IEnumerable<(decimal Amount, string Currency)> items)
    {
        var groups = items
            .GroupBy(item => string.IsNullOrWhiteSpace(item.Currency) ? "EGP" : item.Currency.Trim().ToUpperInvariant())
            .Where(group => group.Sum(item => item.Amount) != 0)
            .Select(group => $"{group.Sum(item => item.Amount):N0} {group.Key}")
            .ToList();
        return groups.Count == 0 ? "0" : string.Join(" + ", groups);
    }

    private sealed record LeadRow(Guid Id, Guid? OwnerId, Guid? ProjectId, Guid? PropertyId, LeadStatus Status);

    private sealed record ContractRow(Guid? OwnerId, decimal Amount, string Currency);

    private sealed record UnitRow(Guid Id, string Title, ListingStatus Status, decimal Price, string Currency);

    private sealed record UserRow(Guid Id, string FullName, string? Email);
}
