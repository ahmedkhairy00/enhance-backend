using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Data;

public static class DatabaseInitializer
{
    public static async Task InitializeAsync(IServiceProvider services, IConfiguration config, ILogger logger, CancellationToken ct = default)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var state = services.GetRequiredService<StartupState>();
        var provider = config["Database:Provider"] ?? "Sqlite";

        // Everything below runs before the API listens, so an exception here does not fail one request: it ends the
        // process, and IIS answers every route with HTTP 500.30 and no explanation. Each step is caught, logged and
        // recorded for /api/health, and the process goes on to serve whatever it can. A schema problem is serious, but
        // an API that answers "my schema failed, here is the error" is worth more than one that answers nothing.
        async Task Step(string name, Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Startup step '{Step}' failed. The API keeps serving and /api/health reports it.", name);
                state.Fail(name, ex);
            }
        }

        await Step("database schema", async () =>
        {
            if (provider.Equals("SqlServer", StringComparison.OrdinalIgnoreCase))
            {
                logger.LogInformation("Applying SQL Server migrations");
                await db.Database.MigrateAsync(ct);
            }
            else
            {
                logger.LogInformation("Ensuring SQLite schema");
                await db.Database.EnsureCreatedAsync(ct);
            }
        });

        // Additive columns for databases that already exist; no-op when they are already there.
        await Step("additive schema patches", () => SchemaPatches.ApplyAsync(db, logger, ct));

        // Plans and anything else the app needs to work at all, before any demo content.
        await Step("reference data", () => ReferenceData.EnsureAsync(db, logger, ct));

        // The developer names projects already carry become records, so the developer filter and picker have
        // something to point at. Idempotent: a project that already has one is left alone.
        await Step("developer records", () => DeveloperBackfill.ApplyAsync(db, logger, ct));

        // The seed itself does not run here. Migrations and the reference data have to be in place before the first
        // request; a catalogue of demo content does not, and on a small host it is heavy enough to outlast the hosting
        // module's startup limit and take the whole site down. SeedRunner runs it once the API is serving, and a seed
        // that fails there costs a log entry instead of a site. See Data/SeedPipeline.cs for the switches.
    }
}
