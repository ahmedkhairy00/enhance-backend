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
        // with the admin Seed:AdminPassword supplies, and the four demo workspaces beside it.
        var seedEnabled = config.GetValue<bool?>("Seed:Enabled") ?? true;
        var demoTenants = config.GetValue<bool?>(DemoTenantSeed.ConfigKey) ?? true;

        // Outside Development the seeder never invents an admin password, and a database with no languages is the
        // one state that needs one, because that is where the admin is created. A missing variable must not take the
        // site down: the whole seed is skipped and the API serves. An empty catalogue is recoverable, an API that
        // answers nothing is not. The guard in the seeder is untouched, so no admin is ever created with a known
        // password, and nothing is written on this path, not even the tenant row.
        var environment = scope.ServiceProvider.GetRequiredService<IHostEnvironment>();
        var passwordMissing = !environment.IsDevelopment() && string.IsNullOrWhiteSpace(config["Seed:AdminPassword"]);
        if (passwordMissing && !await db.Languages.AnyAsync(ct))
        {
            logger.LogWarning(
                "Seeding was skipped: Seed:AdminPassword is not set and a fresh database needs it to create the admin account. Nothing was seeded. Set Seed:AdminPassword and restart; the API is serving without seeded data until then.");
            return;
        }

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
