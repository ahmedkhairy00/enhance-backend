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

        // The owner's workspace and the four demo workspaces are both on by default, each with its own switch to
        // turn it off. A bare production start therefore creates the workspace the site resolves at its own host,
        // with the admin Seed:AdminPassword supplies, and the four demo workspaces beside it. Outside Development
        // the seed still refuses to invent an admin password, so a fresh database needs Seed:AdminPassword set.
        var seedEnabled = config.GetValue<bool?>("Seed:Enabled") ?? true;
        if (seedEnabled)
        {
            await SeedData.SeedAsync(scope.ServiceProvider, config, logger, ct);
        }
        else
        {
            logger.LogInformation("Seeding is disabled for this environment");
        }

        // The four demo workspaces have a switch of their own. It defaults to on, so a production start creates them
        // alongside the owner's workspace without anybody setting anything, and it can be turned off on its own when
        // the demonstration is no longer wanted. Ordinary seeding cannot produce them, and this never touches the
        // workspace the owner already has.
        var demoTenants = config.GetValue<bool?>(DemoTenantSeed.ConfigKey) ?? true;
        if (demoTenants)
        {
            await DemoTenantSeed.SeedAsync(services, logger, ct);
        }
        else
        {
            logger.LogInformation("Demo workspaces are disabled");
        }
    }
}
