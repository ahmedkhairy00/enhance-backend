using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Features.Email;
using Enhance.Api.Infrastructure.Storage;
using Enhance.Api.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Enhance.Api.Infrastructure.Email;

public sealed class CampaignWorker : BackgroundService
{
    private readonly CampaignQueue _queue;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<CampaignWorker> _log;

    public CampaignWorker(CampaignQueue queue, IServiceScopeFactory scopes, ILogger<CampaignWorker> log)
    {
        _queue = queue;
        _scopes = scopes;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var campaignId in _queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                await SendAsync(campaignId, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Campaign {CampaignId} failed", campaignId);
            }
        }
    }

    private async Task SendAsync(Guid campaignId, CancellationToken ct)
    {
        // The worker has no HTTP request, so it resolves the tenant from the campaign itself
        // before it opens the scope that owns the database connection.
        Guid tenantId;
        Tenant? tenant;
        using (var probe = _scopes.CreateScope())
        {
            var probeDb = probe.ServiceProvider.GetRequiredService<AppDbContext>();
            var probeCampaign = await probeDb.EmailCampaigns.AsNoTracking().FirstOrDefaultAsync(c => c.Id == campaignId, ct);
            if (probeCampaign is null) return;
            tenantId = probeCampaign.TenantId;
            tenant = await probeDb.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tenantId, ct);
        }

        using var scope = _scopes.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new Tenant
        {
            Id = tenantId,
            Slug = tenant?.Slug ?? string.Empty,
            ConnectionString = tenant?.ConnectionString
        });
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var sender = scope.ServiceProvider.GetRequiredService<IEmailSender>();
        var storage = scope.ServiceProvider.GetRequiredService<IStorageService>();
        var options = scope.ServiceProvider.GetRequiredService<IOptions<EmailOptions>>().Value;
        var brand = await CampaignComposer.BrandAsync(db, ct);

        var campaign = await db.EmailCampaigns.FirstOrDefaultAsync(c => c.Id == campaignId, ct);
        if (campaign is null || campaign.Status is CampaignStatus.Sent) return;

        if (!await db.EmailRecipients.AnyAsync(r => r.CampaignId == campaignId, ct))
        {
            var targets = await ResolveAudienceAsync(db, campaign, ct);
            var suppressed = await db.EmailSuppressions.AsNoTracking().Select(s => s.Email.ToLower()).ToListAsync(ct);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var target in targets)
            {
                if (string.IsNullOrWhiteSpace(target.Email)) continue;
                if (!seen.Add(target.Email)) continue;
                var recipient = new EmailRecipient
                {
                    CampaignId = campaign.Id,
                    Email = target.Email,
                    Name = target.Name,
                    UnsubscribeToken = Guid.NewGuid().ToString("N"),
                    Status = suppressed.Contains(target.Email.ToLower()) ? RecipientStatus.Skipped : RecipientStatus.Pending
                };
                db.EmailRecipients.Add(recipient);
            }
            await db.SaveChangesAsync(ct);
        }

        campaign.Status = CampaignStatus.Sending;
        campaign.StartedAt ??= DateTimeOffset.UtcNow;
        campaign.TotalCount = await db.EmailRecipients.CountAsync(r => r.CampaignId == campaignId, ct);
        await db.SaveChangesAsync(ct);

        // The body is drawn once, for the whole list. Only the unsubscribe link in the footer differs per recipient,
        // so a thousand recipients no longer mean a thousand renders of the same blocks.
        var composed = await CampaignComposer.ComposeBodyAsync(db, storage, options, campaign, ct);

        // A provider throttles, and worse, blocks an account that hands it a thousand messages at once. The pause below
        // spreads the list over time; zero means no pause, which is what the file outbox wants.
        var pause = options.MaxPerMinute > 0 ? TimeSpan.FromSeconds(60.0 / options.MaxPerMinute) : TimeSpan.Zero;
        var lastSend = DateTimeOffset.MinValue;

        // Send in batches until nothing is pending. One batch used to be the whole job, which silently left
        // every recipient past the five hundredth marked Pending forever while the campaign said Sent.
        while (true)
        {
            var pending = await db.EmailRecipients
                .Where(r => r.CampaignId == campaignId && r.Status == RecipientStatus.Pending)
                .OrderBy(r => r.Email)
                .Take(500)
                .ToListAsync(ct);
            if (pending.Count == 0) break;

            foreach (var recipient in pending)
            {
                if (ct.IsCancellationRequested) break;
                var unsubscribeUrl = $"{options.PublicApiUrl.TrimEnd('/')}/api/public/unsubscribe?token={recipient.UnsubscribeToken}";
                var html = CampaignComposer.Wrap(brand, campaign.Subject, campaign.Preheader, composed, unsubscribeUrl);
                if (pause > TimeSpan.Zero && lastSend != DateTimeOffset.MinValue)
                {
                    var wait = pause - (DateTimeOffset.UtcNow - lastSend);
                    if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
                }

                try
                {
                    await sender.SendAsync(new EmailMessage(recipient.Email, recipient.Name, campaign.Subject, html,
                        composed.Text, unsubscribeUrl), ct);
                    lastSend = DateTimeOffset.UtcNow;
                    recipient.Status = RecipientStatus.Sent;
                    recipient.SentAt = DateTimeOffset.UtcNow;
                    recipient.Error = null;
                    campaign.SentCount++;
                }
                catch (Exception ex)
                {
                    recipient.Status = RecipientStatus.Failed;
                    recipient.Error = ex.Message.Length > 900 ? ex.Message[..900] : ex.Message;
                    campaign.FailedCount++;
                }
                await db.SaveChangesAsync(ct);
            }

            if (ct.IsCancellationRequested) break;
        }

        var left = await db.EmailRecipients.CountAsync(r => r.CampaignId == campaignId && r.Status == RecipientStatus.Pending, ct);
        if (left > 0)
            _log.LogWarning("Campaign {CampaignId} stopped with {Pending} recipients still pending", campaignId, left);

        campaign.SkippedCount = await db.EmailRecipients.CountAsync(r => r.CampaignId == campaignId && r.Status == RecipientStatus.Skipped, ct);
        campaign.TotalCount = await db.EmailRecipients.CountAsync(r => r.CampaignId == campaignId, ct);
        campaign.CompletedAt = DateTimeOffset.UtcNow;
        campaign.Status = campaign.FailedCount > 0 && campaign.SentCount == 0
            ? CampaignStatus.Failed
            : campaign.FailedCount > 0 ? CampaignStatus.PartiallyFailed : CampaignStatus.Sent;
        await db.SaveChangesAsync(ct);
    }

    private static async Task<List<(string Email, string? Name)>> ResolveAudienceAsync(AppDbContext db, EmailCampaign campaign, CancellationToken ct)
    {
        var result = new List<(string, string?)>();

        // The second line: the same rule the composer and the write enforce, applied at the moment the list is built,
        // so a campaign queued before the rule existed cannot mail a workspace from a broker's account.
        var composerRoles = await (
            from userRole in db.UserRoles
            join role in db.Roles on userRole.RoleId equals role.Id
            where userRole.UserId == campaign.CreatedByUserId
            select role.Name).ToListAsync(ct);
        // Nothing is sent and the campaign completes with no recipients: a refusal that stops a broker mailing a
        // workspace is worth more than a log line nobody reads at three in the morning.
        if (!Enhance.Api.Features.Email.CampaignAudienceRules.MayUse(composerRoles, campaign.Audience))
            return result;

        // A campaign composed by a team's manager reaches that team and no further: the team recorded on the campaign
        // when it was queued is the audience it was composed for. An admin's campaign carries no team, so it reaches
        // the workspace exactly as it always did.
        HashSet<Guid>? members = null;
        if (campaign.TeamId is { } teamId)
            members = (await db.Users.AsNoTracking().Where(u => u.TeamId == teamId).Select(u => u.Id).ToListAsync(ct))
                .ToHashSet();

        if (campaign.Audience is AudienceKind.Users or AudienceKind.Everyone)
        {
            var userQuery = db.Users.AsNoTracking().Where(u => u.IsActive && u.Email != null);
            if (members is not null) userQuery = userQuery.Where(u => members.Contains(u.Id));
            var users = await userQuery
                .Select(u => new { u.Email, u.FullName })
                .ToListAsync(ct);
            result.AddRange(users.Select(u => (u.Email!, (string?)u.FullName)));
        }

        if (campaign.Audience is AudienceKind.Leads or AudienceKind.Everyone)
        {
            var leadQuery = db.Leads.AsNoTracking().Where(l => l.Status != LeadStatus.Spam);
            if (members is not null) leadQuery = leadQuery.Where(l => l.OwnerId != null && members.Contains(l.OwnerId.Value));
            var leads = await leadQuery
                .Select(l => new { l.Email, l.Name })
                .ToListAsync(ct);
            result.AddRange(leads.Select(l => (l.Email, (string?)l.Name)));
        }

        // The VIP list: leads an admin marked, never one the system guessed. Spam stays out whatever the mark says.
        if (campaign.Audience is AudienceKind.Vip)
        {
            var vipQuery = db.Leads.AsNoTracking().Where(l => l.IsVip && l.Status != LeadStatus.Spam);
            if (members is not null) vipQuery = vipQuery.Where(l => l.OwnerId != null && members.Contains(l.OwnerId.Value));
            var vips = await vipQuery
                .Select(l => new { l.Email, l.Name })
                .ToListAsync(ct);
            result.AddRange(vips.Select(l => (l.Email, (string?)l.Name)));
        }

        // A role audience is the workspace's own team: everyone active holding that one role.
        if (campaign.Audience is AudienceKind.Role && !string.IsNullOrWhiteSpace(campaign.AudienceRole))
        {
            var role = await db.Roles.AsNoTracking()
                .FirstOrDefaultAsync(r => r.Name != null && r.Name.ToLower() == campaign.AudienceRole.ToLower(), ct);
            if (role is not null)
            {
                var inRole = await db.UserRoles.AsNoTracking().Where(ur => ur.RoleId == role.Id).Select(ur => ur.UserId).ToListAsync(ct);
                if (members is not null) inRole = inRole.Where(id => members.Contains(id)).ToList();
                var people = await db.Users.AsNoTracking()
                    .Where(u => u.IsActive && u.Email != null && inRole.Contains(u.Id))
                    .Select(u => new { u.Email, u.FullName })
                    .ToListAsync(ct);
                result.AddRange(people.Select(u => (u.Email!, (string?)u.FullName)));
            }
        }

        if (campaign.Audience is AudienceKind.Custom && !string.IsNullOrWhiteSpace(campaign.CustomRecipients))
        {
            foreach (var raw in campaign.CustomRecipients.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var email = raw.Trim();
                if (email.Contains('@')) result.Add((email, null));
            }
        }

        return result;
    }
}
