using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Infrastructure.Email;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Infrastructure.Leads;

/// <summary>
/// Decides who works an enquiry and tells that person. The property's own advisor wins, otherwise the
/// salesperson with the fewest open enquiries, so the load evens out instead of piling on one desk.
/// </summary>
public sealed class LeadRoutingService
{
    private readonly AppDbContext _db;
    private readonly IEmailSender _email;
    private readonly ILogger<LeadRoutingService> _log;
    private readonly bool _assignUnowned;

    public LeadRoutingService(AppDbContext db, IEmailSender email, ILogger<LeadRoutingService> log, IConfiguration config)
    {
        _db = db;
        _email = email;
        _log = log;
        _assignUnowned = config.GetValue("Routing:AssignToLeastLoadedWhenUnowned", true);
    }

    public async Task<(AppUser? Owner, string Reason)> PickOwnerAsync(Guid? propertyId, Guid? projectId = null, CancellationToken ct = default)
    {
        // The project's owner comes first: the person who runs that development gets every enquiry on it,
        // whatever advisor happens to be listed on the individual unit.
        Guid? resolvedProject = projectId;
        Property? property = null;
        if (propertyId is not null)
        {
            property = await _db.Properties.AsNoTracking().Include(p => p.Agent)
                .FirstOrDefaultAsync(p => p.Id == propertyId, ct);
            resolvedProject ??= property?.ProjectId;
        }

        if (resolvedProject is not null)
        {
            var projectOwner = await _db.Projects.AsNoTracking().Include(p => p.Owner)
                .Where(p => p.Id == resolvedProject)
                .Select(p => p.Owner)
                .FirstOrDefaultAsync(ct);
            if (projectOwner is { IsActive: true } owner)
                return (owner, "Owner of the project");
        }

        if (property?.Agent is { IsActive: true } advisor)
            return (advisor, "Advisor on the property");

        // Nothing owns it. By default it still goes to the least loaded salesperson, which is the behaviour
        // that existed before; set Routing:AssignToLeastLoadedWhenUnowned to false to leave it in the
        // unassigned pool for the admin to hand out instead.
        if (!_assignUnowned) return (null, "Unowned: waiting for the admin to assign");

        var sales = await _db.Users.AsNoTracking().Where(u => u.IsActive).ToListAsync(ct);
        if (sales.Count == 0) return (null, "No team member available");

        var salesIds = await (
            from userRole in _db.UserRoles
            join role in _db.Roles on userRole.RoleId equals role.Id
            where role.Name == "Sales" || role.Name == "Manager"
            select userRole.UserId).ToListAsync(ct);

        var candidates = sales.Where(u => salesIds.Contains(u.Id)).ToList();
        if (candidates.Count == 0) candidates = sales;

        var openCounts = await _db.Leads.AsNoTracking()
            .Where(l => l.OwnerId != null && l.Status != LeadStatus.Closed && l.Status != LeadStatus.Spam)
            .GroupBy(l => l.OwnerId!.Value)
            .Select(g => new { OwnerId = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        var chosen = candidates
            .OrderBy(u => openCounts.FirstOrDefault(c => c.OwnerId == u.Id)?.Count ?? 0)
            .ThenBy(u => u.CreatedAt)
            .First();

        var load = openCounts.FirstOrDefault(c => c.OwnerId == chosen.Id)?.Count ?? 0;
        return (chosen, load == 0 ? "First in the rotation" : $"Least loaded ({load} open)");
    }

    public async Task<AppUser?> AssignAsync(Lead lead, CancellationToken ct = default)
    {
        var (owner, reason) = await PickOwnerAsync(lead.PropertyId, lead.ProjectId, ct);
        if (owner is null) return null;

        lead.OwnerId = owner.Id;
        lead.AssignedAt = DateTimeOffset.UtcNow;
        lead.RoutingReason = reason;
        lead.NextStep ??= "Call the customer and confirm what they are looking for.";
        lead.NextStepDueAt ??= DateTimeOffset.UtcNow.AddDays(1);
        return owner;
    }

    /// <summary>The conversation the assistant had, so the advisor opens with context rather than a name.</summary>
    private static string AssistantRows(Lead lead)
    {
        if (string.IsNullOrWhiteSpace(lead.AssistantContextJson)) return string.Empty;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(lead.AssistantContextJson);
            var root = doc.RootElement;
            string? Text(string name) => root.TryGetProperty(name, out var v) && v.ValueKind != System.Text.Json.JsonValueKind.Null ? v.ToString() : null;
            var rows = new List<string>();
            if (Text("budget") is { } budget) rows.Add($"<tr><td><strong>Budget</strong></td><td>{System.Net.WebUtility.HtmlEncode(budget)} {System.Net.WebUtility.HtmlEncode(Text("currency") ?? "")}</td></tr>");
            if (Text("location") is { } location) rows.Add($"<tr><td><strong>Looking in</strong></td><td>{System.Net.WebUtility.HtmlEncode(location)}</td></tr>");
            if (Text("beds") is { } beds) rows.Add($"<tr><td><strong>Bedrooms</strong></td><td>{System.Net.WebUtility.HtmlEncode(beds)}</td></tr>");
            if (Text("readiness") is { } readiness) rows.Add($"<tr><td><strong>Wants</strong></td><td>{System.Net.WebUtility.HtmlEncode(readiness)}</td></tr>");
            if (Text("preferredPropertyTitle") is { } unit) rows.Add($"<tr><td><strong>Unit discussed</strong></td><td>{System.Net.WebUtility.HtmlEncode(unit)}</td></tr>");
            if (root.TryGetProperty("transcript", out var transcript) && transcript.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                var lines = transcript.EnumerateArray().Select(l => System.Net.WebUtility.HtmlEncode(l.ToString())).ToList();
                if (lines.Count > 0) rows.Add($"<tr><td valign=\"top\"><strong>Conversation</strong></td><td>{string.Join("<br/>", lines)}</td></tr>");
            }
            return string.Join("\n              ", rows);
        }
        catch { return string.Empty; }
    }

    public async Task NotifyOwnerAsync(Lead lead, AppUser owner, string? propertyTitle, string? brand, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(owner.Email)) return;

        var body = $"""
            <p>A new enquiry is yours to work.</p>
            <table cellpadding="6" cellspacing="0" style="font-size:14px">
              <tr><td><strong>Name</strong></td><td>{System.Net.WebUtility.HtmlEncode(lead.Name)}</td></tr>
              <tr><td><strong>Email</strong></td><td>{System.Net.WebUtility.HtmlEncode(lead.Email)}</td></tr>
              <tr><td><strong>Phone</strong></td><td>{System.Net.WebUtility.HtmlEncode(lead.Phone ?? "not given")}</td></tr>
              <tr><td><strong>Property</strong></td><td>{System.Net.WebUtility.HtmlEncode(propertyTitle ?? "general enquiry")}</td></tr>
              <tr><td><strong>Why you</strong></td><td>{System.Net.WebUtility.HtmlEncode(lead.RoutingReason ?? "rotation")}</td></tr>
              <tr><td><strong>Next step</strong></td><td>{System.Net.WebUtility.HtmlEncode(lead.NextStep ?? "Call the customer")}</td></tr>
              {AssistantRows(lead)}
            </table>
            <p>{(string.IsNullOrWhiteSpace(lead.Message) ? "" : "They wrote: " + System.Net.WebUtility.HtmlEncode(lead.Message))}</p>
            <p>When you speak to them, tell them about the current offers on this project and set the next step in the back office.</p>
            """;

        try
        {
            await _email.SendAsync(new EmailMessage(owner.Email, owner.FullName,
                $"New enquiry: {lead.Name} - {propertyTitle ?? "general"}", EmailTemplates.Wrap(brand ?? "Enhance", "An enquiry is assigned to you", body, null, null)), ct);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Could not notify {Owner} about lead {Lead}", owner.Email, lead.Id);
        }
    }
}
