using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Infrastructure.Storage;
using Enhance.Api.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Enhance.Api.Infrastructure.Email;

/// <summary>
/// The queue's reader. It owns the one thing a send cannot work out for itself - which workspace the campaign belongs
/// to, and the scope that opens that workspace's database - and hands the rest to <see cref="CampaignDelivery"/>.
/// </summary>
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

        var delivery = new CampaignDelivery(
            scope.ServiceProvider.GetRequiredService<AppDbContext>(),
            scope.ServiceProvider.GetRequiredService<IEmailSender>(),
            scope.ServiceProvider.GetRequiredService<IStorageService>(),
            scope.ServiceProvider.GetRequiredService<IOptions<EmailOptions>>().Value,
            _log);

        await delivery.DeliverAsync(campaignId, ct);
    }
}
