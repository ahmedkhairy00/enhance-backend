using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Infrastructure.Email;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Infrastructure.Leads;

/// <summary>
/// Nudges the owner when a next step is overdue. One reminder per lead per day, so nobody is buried.
/// </summary>
public sealed class LeadFollowUpWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<LeadFollowUpWorker> _log;

    public LeadFollowUpWorker(IServiceScopeFactory scopes, ILogger<LeadFollowUpWorker> log)
    {
        _scopes = scopes;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await RunAsync(stoppingToken); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { _log.LogWarning(ex, "Lead follow-up pass failed"); }

            await Task.Delay(TimeSpan.FromHours(1), stoppingToken);
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var sender = scope.ServiceProvider.GetRequiredService<IEmailSender>();

        var now = DateTimeOffset.UtcNow;
        var due = await db.Leads.Include(l => l.Owner).Include(l => l.Property)
            .Where(l => l.OwnerId != null && l.NextStepDueAt != null && l.NextStepDueAt <= now &&
                        l.Status != LeadStatus.Closed && l.Status != LeadStatus.Spam &&
                        (l.LastFollowUpAt == null || l.LastFollowUpAt < now.AddHours(-23)))
            .Take(200)
            .ToListAsync(ct);

        foreach (var lead in due)
        {
            if (lead.Owner?.Email is null) continue;
            var body = $"""
                <p>The next step on this enquiry is due.</p>
                <p><strong>{System.Net.WebUtility.HtmlEncode(lead.Name)}</strong> - {System.Net.WebUtility.HtmlEncode(lead.Property?.Title ?? "general enquiry")}</p>
                <p>Next step: {System.Net.WebUtility.HtmlEncode(lead.NextStep ?? "Call the customer")}</p>
                <p>Tell them about the current offers while you are on the call, and move the stage when it changes.</p>
                """;
            try
            {
                await sender.SendAsync(new EmailMessage(lead.Owner.Email, lead.Owner.FullName,
                    $"Follow up today: {lead.Name}", EmailTemplates.Wrap("Enhance", "Follow up today", body, null, null)), ct);
                lead.LastFollowUpAt = now;
                lead.FollowUpCount++;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Follow-up email failed for lead {Lead}", lead.Id);
            }
        }

        if (due.Count > 0) await db.SaveChangesAsync(ct);
    }
}
