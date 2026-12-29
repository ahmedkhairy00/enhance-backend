using Enhance.Api.Data;
using Enhance.Api.Infrastructure.Configuration;
using Enhance.Api.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Tenancy;

/// <summary>
/// The workspace the platform itself lives in, and the workspace the console's own content screens work on.
///
/// The console edits the platform's page, not the page of whoever is signed in. Those are the same workspace only
/// while the console is used from inside it, and they stop being the same the moment a console component is granted
/// to somebody outside it: a workspace Admin in a customer workspace who is granted <c>platform.content</c> would open
/// the Front page screen on their own page, save onto it, and see a saved page with no error, while the platform's real
/// page stayed exactly as it was. That is the failure this type exists to make impossible.
///
/// So the console's content routes bind this workspace explicitly instead of trusting the session's. It is the same
/// value the page itself was written into: <c>Tenancy:DefaultSlug</c>, the setting
/// <see cref="PlatformPageEnsure"/> reads at start.
/// </summary>
public static class PlatformWorkspace
{
    public const string Setting = "Tenancy:DefaultSlug";

    /// <summary>
    /// Binds the request to the platform's workspace. Null means it did; anything else is the answer to send back.
    /// A deployment whose slug is missing or names no active workspace cannot serve the platform's own page, and it
    /// says which value it looked for rather than serving somebody else's page.
    /// </summary>
    public static async Task<IResult?> BindAsync(AppDbContext db, ITenantContext tenant, IConfiguration config,
        ILogger logger, CancellationToken ct)
    {
        var slug = Settings.Read(config, Setting);
        if (string.IsNullOrWhiteSpace(slug))
        {
            logger.LogWarning(
                "The platform's own page was not served: {Setting} is not set, so there is no way to tell which workspace is the platform's own.",
                Setting);
            return Results.Problem(
                $"No workspace is configured as the platform's own: {Setting} is not set.",
                statusCode: StatusCodes.Status500InternalServerError);
        }

        var workspace = await db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Slug == slug && t.IsActive, ct);
        if (workspace is null)
        {
            logger.LogWarning(
                "The platform's own page was not served: no active workspace has the slug {Slug} that {Setting} names.",
                slug, Setting);
            return Results.Problem(
                $"No active workspace has the slug '{slug}' that {Setting} names.",
                statusCode: StatusCodes.Status500InternalServerError);
        }

        tenant.Set(workspace);
        return null;
    }
}
