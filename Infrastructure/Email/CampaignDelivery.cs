using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Features.Email;
using Enhance.Api.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Infrastructure.Email;

/// <summary>
/// One campaign, from a queued record to a list of sent messages. It is a class of its own rather than the body of
/// the worker so the send can be driven by a test with a sender that records instead of mailing: the question a test
/// asks about an audience is who was written to, and that question should not need a hosted service to answer.
///
/// <para>The worker owns the tenant scope the send runs in and nothing else.</para>
/// </summary>
public sealed class CampaignDelivery
{
    private readonly AppDbContext _db;
    private readonly IEmailSender _sender;
    private readonly IStorageService _storage;
    private readonly EmailOptions _options;
    private readonly ILogger _log;

    public CampaignDelivery(AppDbContext db, IEmailSender sender, IStorageService storage, EmailOptions options,
        ILogger log)
    {
        _db = db;
        _sender = sender;
        _storage = storage;
        _options = options;
        _log = log;
    }

    public async Task DeliverAsync(Guid campaignId, CancellationToken ct)
    {
        var campaign = await _db.EmailCampaigns.FirstOrDefaultAsync(c => c.Id == campaignId, ct);
        if (campaign is null || campaign.Status is CampaignStatus.Sent) return;

        // A target that was set and no longer resolves must never become "nobody was named, so mail everyone": an
        // explicitly narrowed campaign that widens is a message to the whole workspace that cannot be recalled. The
        // surviving teams are mailed, and when none survive nothing is sent and the campaign says why.
        var named = CampaignTarget.Of(campaign);
        if (named.Count > 0)
        {
            var live = await CampaignTarget.LiveTeamsAsync(_db, named, ct);
            if (live.Count == 0)
            {
                campaign.Status = CampaignStatus.Failed;
                campaign.StatusReason =
                    "None of the teams this campaign was addressed to still exists, so nothing was sent.";
                campaign.CompletedAt = DateTimeOffset.UtcNow;
                campaign.TotalCount = 0;
                await _db.SaveChangesAsync(ct);
                _log.LogWarning("Campaign {CampaignId} was addressed to {Teams} team(s) that no longer exist; nothing was sent",
                    campaignId, named.Count);
                return;
            }

            if (live.Count < named.Count)
            {
                campaign.StatusReason = named.Count - live.Count == 1
                    ? "One of the teams this campaign was addressed to no longer exists, so it was sent to the rest."
                    : $"{named.Count - live.Count} of the teams this campaign was addressed to no longer exist, so it was sent to the rest.";
                // What the send actually used, so the record does not keep pointing at a team that is gone.
                campaign.AudienceTeamIds = CampaignTarget.Format(live);
            }
        }

        if (!await _db.EmailRecipients.AnyAsync(r => r.CampaignId == campaignId, ct))
        {
            var targets = await CampaignAudience.ResolveAsync(_db, campaign, ct);
            var suppressed = await _db.EmailSuppressions.AsNoTracking().Select(s => s.Email.ToLower()).ToListAsync(ct);
            foreach (var target in targets)
            {
                var recipient = new EmailRecipient
                {
                    CampaignId = campaign.Id,
                    Email = target.Email,
                    Name = target.Name,
                    UnsubscribeToken = Guid.NewGuid().ToString("N"),
                    Status = suppressed.Contains(target.Email.ToLower()) ? RecipientStatus.Skipped : RecipientStatus.Pending
                };
                _db.EmailRecipients.Add(recipient);
            }
            await _db.SaveChangesAsync(ct);
        }

        campaign.Status = CampaignStatus.Sending;
        campaign.StartedAt ??= DateTimeOffset.UtcNow;
        campaign.TotalCount = await _db.EmailRecipients.CountAsync(r => r.CampaignId == campaignId, ct);
        await _db.SaveChangesAsync(ct);

        // The body is drawn once, for the whole list. Only the unsubscribe link in the footer differs per recipient,
        // so a thousand recipients no longer mean a thousand renders of the same blocks.
        var brand = await CampaignComposer.BrandAsync(_db, ct);
        var composed = await CampaignComposer.ComposeBodyAsync(_db, _storage, _options, campaign, ct);

        // A provider throttles, and worse, blocks an account that hands it a thousand messages at once. The pause below
        // spreads the list over time; zero means no pause, which is what the file outbox wants.
        var pause = _options.MaxPerMinute > 0 ? TimeSpan.FromSeconds(60.0 / _options.MaxPerMinute) : TimeSpan.Zero;
        var lastSend = DateTimeOffset.MinValue;

        // Send in batches until nothing is pending. One batch used to be the whole job, which silently left
        // every recipient past the five hundredth marked Pending forever while the campaign said Sent.
        while (true)
        {
            var pending = await _db.EmailRecipients
                .Where(r => r.CampaignId == campaignId && r.Status == RecipientStatus.Pending)
                .OrderBy(r => r.Email)
                .Take(500)
                .ToListAsync(ct);
            if (pending.Count == 0) break;

            foreach (var recipient in pending)
            {
                if (ct.IsCancellationRequested) break;
                var unsubscribeUrl = $"{_options.PublicApiUrl.TrimEnd('/')}/api/public/unsubscribe?token={recipient.UnsubscribeToken}";
                var html = CampaignComposer.Wrap(brand, campaign.Subject, campaign.Preheader, composed, unsubscribeUrl);
                if (pause > TimeSpan.Zero && lastSend != DateTimeOffset.MinValue)
                {
                    var wait = pause - (DateTimeOffset.UtcNow - lastSend);
                    if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
                }

                try
                {
                    await _sender.SendAsync(new EmailMessage(recipient.Email, recipient.Name, campaign.Subject, html,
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
                await _db.SaveChangesAsync(ct);
            }

            if (ct.IsCancellationRequested) break;
        }

        var left = await _db.EmailRecipients.CountAsync(r => r.CampaignId == campaignId && r.Status == RecipientStatus.Pending, ct);
        if (left > 0)
            _log.LogWarning("Campaign {CampaignId} stopped with {Pending} recipients still pending", campaignId, left);

        campaign.SkippedCount = await _db.EmailRecipients.CountAsync(r => r.CampaignId == campaignId && r.Status == RecipientStatus.Skipped, ct);
        campaign.TotalCount = await _db.EmailRecipients.CountAsync(r => r.CampaignId == campaignId, ct);
        campaign.CompletedAt = DateTimeOffset.UtcNow;
        campaign.Status = campaign.FailedCount > 0 && campaign.SentCount == 0
            ? CampaignStatus.Failed
            : campaign.FailedCount > 0 ? CampaignStatus.PartiallyFailed : CampaignStatus.Sent;
        await _db.SaveChangesAsync(ct);
    }
}
