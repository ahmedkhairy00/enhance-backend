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

    public LeadRoutingService(AppDbContext db, IEmailSender email, ILogger<LeadRoutingService> log)
    {
        _db = db;
        _email = email;
        _log = log;
    }

    public async Task<(AppUser? Owner, string Reason)> PickOwnerAsync(Guid? propertyId, CancellationToken ct = default)
    {
        if (propertyId is not null)
        {
            var property = await _db.Properties.AsNoTracking().Include(p => p.Agent)
                .FirstOrDefaultAsync(p => p.Id == propertyId, ct);
            if (property?.Agent is { IsActive: true } agent)
                return (agent, "Advisor on the property");
        }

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
        var (owner, reason) = await PickOwnerAsync(lead.PropertyId, ct);
        if (owner is null) return null;

        lead.OwnerId = owner.Id;
        lead.AssignedAt = DateTimeOffset.UtcNow;
        lead.RoutingReason = reason;
        lead.NextStep ??= "Call the customer and confirm what they are looking for.";
        lead.NextStepDueAt ??= DateTimeOffset.UtcNow.AddDays(1);
        return owner;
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
