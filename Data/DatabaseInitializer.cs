using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Data;

public static class DatabaseInitializer
{
    public static async Task InitializeAsync(IServiceProvider services, IConfiguration config, ILogger logger, CancellationToken ct = default)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var provider = config["Database:Provider"] ?? "Sqlite";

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

        // Additive columns for databases that already exist; no-op when they are already there.
        await SchemaPatches.ApplyAsync(db, logger, ct);

        // Plans and anything else the app needs to work at all, before any demo content.
        await ReferenceData.EnsureAsync(db, logger, ct);

        // Seeding is a development convenience that production has to ask for explicitly. The old default was
        // "on", which meant a deployment that forgot the setting would try to seed a public database.
        var environment = scope.ServiceProvider.GetRequiredService<IHostEnvironment>();
        var seedEnabled = config.GetValue<bool?>("Seed:Enabled") ?? environment.IsDevelopment();
        if (seedEnabled)
        {
            await SeedData.SeedAsync(scope.ServiceProvider, config, logger, ct);
        }
        else
        {
            logger.LogInformation("Seeding is disabled for this environment");
        }
    }
}
