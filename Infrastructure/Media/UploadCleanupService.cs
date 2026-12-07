using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Enhance.Api.Infrastructure.Media;

/// <summary>
/// Deletes abandoned upload sessions and their temp parts. A session that has not moved for 24 hours
/// is never going to finish, so the disk it holds goes back.
/// </summary>
public sealed class UploadCleanupService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly MediaOptions _options;
    private readonly ILogger<UploadCleanupService> _log;

    public UploadCleanupService(IServiceScopeFactory scopes, IOptions<MediaOptions> options, ILogger<UploadCleanupService> log)
    {
        _scopes = scopes;
        _options = options.Value;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await CleanAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Upload cleanup failed");
            }

            await Task.Delay(TimeSpan.FromHours(1), stoppingToken);
        }
    }

    private async Task CleanAsync(CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var cutoff = DateTimeOffset.UtcNow.AddHours(-24);

        var stale = await db.UploadSessions
            .Where(s => s.Status == UploadSessionStatus.Open && s.UpdatedAt < cutoff)
            .Take(500)
            .ToListAsync(ct);

        foreach (var session in stale)
        {
            var directory = Path.Combine(_options.UploadTempPath, session.TenantId.ToString("N"), session.Id.ToString("N"));
            try { if (Directory.Exists(directory)) Directory.Delete(directory, true); } catch (IOException) { }
            session.Status = UploadSessionStatus.Expired;
            session.UpdatedAt = DateTimeOffset.UtcNow;
        }

        if (stale.Count > 0)
        {
            await db.SaveChangesAsync(ct);
            _log.LogInformation("Expired {Count} abandoned upload sessions", stale.Count);
        }
    }
}
