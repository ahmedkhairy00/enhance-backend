namespace Enhance.Api.Data;

/// <summary>
/// Runs the seed once the application is serving. It waits a few seconds first so the first request never competes
/// with it, and it catches everything: a failed seed is a log entry and a site without content, never a site that
/// will not start. The next start tries again, and every step is idempotent.
/// </summary>
public sealed class SeedRunner : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly IConfiguration _config;
    private readonly ILogger<SeedRunner> _log;

    public SeedRunner(IServiceProvider services, IConfiguration config, ILogger<SeedRunner> log)
    {
        _services = services;
        _config = config;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            await SeedPipeline.RunAsync(_services, _config, _log, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The site is shutting down; the next start seeds.
        }
        catch (Exception ex)
        {
            _log.LogError(ex,
                "Seeding failed. The API keeps serving without the seeded data, and the seed runs again on the next start.");
        }
    }
}
