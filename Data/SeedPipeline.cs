using Enhance.Api.Data;
using Enhance.Api.Infrastructure.Configuration;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Data;

/// <summary>
/// The seeding half of the first-run work, kept apart from the schema half so it can run after the application is
/// listening. Migrations have to happen before the first request; a catalogue of demo content does not, and on a
/// small host it is heavy enough (photographs through the image pipeline, a hundred files on disk) that doing it
/// inside the startup window can outlast the hosting module's startup limit or run out of memory. When that happens
/// the whole site goes down over content nobody is waiting for, which is the wrong trade.
/// </summary>
public static class SeedPipeline
{
    public static async Task RunAsync(IServiceProvider services, IConfiguration config, ILogger logger, CancellationToken ct = default)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // Seeding itself defaults to on; the demo workspaces below do not, and neither switch implies the other.
        var seedEnabled = Settings.ReadBool(config, "Seed:Enabled") ?? true;

        // Demo workspaces are a demonstration, not a default, and the shipped configuration says so: the switch is
        // false in appsettings.json and a missing value reads as false. They hold invented companies and sixteen
        // fixed passwords that anyone can read in this public repository, so a deployment has to ask for them by
        // name, and production refuses even when it asks: a real customer's platform must never carry an account
        // whose password is in the source.
        var environment = scope.ServiceProvider.GetRequiredService<IHostEnvironment>();
        var askedForDemo = Settings.ReadBool(config, DemoTenantSeed.ConfigKey) ?? false;
        var demoTenants = askedForDemo && !environment.IsProduction();
        if (askedForDemo && environment.IsProduction())
        {
            logger.LogError("Demo workspaces were requested but this is Production: they were NOT created. " +
                            "Demo accounts carry fixed passwords and belong in a demonstration environment only.");
        }

        // Outside Development the seeder never invents an admin password, and a database with no languages is the
        // one state that needs one, because that is where the admin is created. A missing variable must not take the
        // site down: the whole seed is skipped and the API serves. An empty catalogue is recoverable, an API that
        // answers nothing is not. The guard in the seeder is untouched, so no admin is ever created with a known
        // password, and nothing is written on this path, not even the tenant row.
        var passwordMissing = !environment.IsDevelopment() && string.IsNullOrWhiteSpace(Settings.Read(config, "Seed:AdminPassword"));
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

        // The landing page and the "what we offer" page are the platform's own, and the words they carried promised
        // things the product does not do. This rewrites them in every workspace that still holds the old text and
        // leaves a workspace whose owner has written its own words alone. On unless switched off: the page it fixes
        // is the one a customer reads first, and it is idempotent, so a second start writes nothing.
        var landingCopy = Settings.Read(config, Features.Tenancy.LandingCopyRevision.ConfigKey);
        if (!string.Equals(landingCopy?.Trim(), "false", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(landingCopy?.Trim(), "0", StringComparison.OrdinalIgnoreCase))
        {
            await Features.Tenancy.LandingCopyRevision.RunAsync(db, logger, ct);
        }

        // The platform's own front page, for a database that was seeded before the page existed: the seeder returns
        // early once a workspace has site settings, so without this pass the page would only ever exist on a database
        // built from scratch. It creates the page when it is absent and never edits one that is there.
        var platformPage = Settings.Read(config, Features.Tenancy.PlatformPageEnsure.ConfigKey);
        if (!string.Equals(platformPage?.Trim(), "false", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(platformPage?.Trim(), "0", StringComparison.OrdinalIgnoreCase))
        {
            await Features.Tenancy.PlatformPageEnsure.RunAsync(db,
                scope.ServiceProvider.GetRequiredService<Enhance.Api.Infrastructure.Tenancy.ITenantContext>(), config, logger, ct);
        }

        // The catalogue carried real developers' compound names. This moves a database seeded before the rename onto
        // invented ones, and only where the stored text is still the seed's own. See CatalogueRename.
        var catalogueRename = Settings.Read(config, Features.Tenancy.CatalogueRename.ConfigKey);
        if (!string.Equals(catalogueRename?.Trim(), "false", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(catalogueRename?.Trim(), "0", StringComparison.OrdinalIgnoreCase))
        {
            await Features.Tenancy.CatalogueRename.RunAsync(db, logger, ct);
        }

        // The one-off pass that gives the workspaces made before the seed learned the other languages their menu
        // back. Off unless somebody asks for it: "report" counts the rows and writes nothing, "true" writes them,
        // and either way it only fills gaps. See TranslationBackfill for what it refuses to touch.
        var backfill = Settings.Read(config, Features.Tenancy.TranslationBackfill.ConfigKey);
        if (!string.IsNullOrWhiteSpace(backfill))
        {
            var apply = backfill.Trim().ToLowerInvariant() is "true" or "1" or "yes" or "apply";
            await Features.Tenancy.TranslationBackfill.RunAsync(db, apply, logger, ct);
            if (apply) await Features.Tenancy.TranslationBackfill.ApplyAsync(db, logger, ct);
        }
    }
}
