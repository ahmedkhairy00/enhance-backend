using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Data;

/// <summary>
/// The data the application cannot run without, as opposed to the demo content the seeder writes.
/// A production database starts empty, and signup refuses to create a workspace without a plan, so the
/// plans have to exist on the very first start whether or not seeding is switched on. Idempotent: an
/// existing database keeps the plans it has.
/// </summary>
public static class ReferenceData
{
    public static async Task EnsureAsync(AppDbContext db, ILogger logger, CancellationToken ct = default)
    {
        if (await db.Plans.AnyAsync(ct)) return;

    var starter = new Plan
    {
        Code = "starter", Name = "Starter", SortOrder = 1,
        Description = "One office getting its catalogue online.",
        PriceEgp = 2900, PriceUsd = 59, IntervalMonths = 1,
        MaxProperties = 50, MaxProjects = 5, MaxUsers = 3, MaxStorageMb = 5000, MaxLanguages = 2,
        AllowsCampaigns = false, AllowsCustomDomain = false,
        Features = new List<PlanFeature>
        {
            new() { Label = "Public site with your own content", SortOrder = 1 },
            new() { Label = "Media pipeline to WebP", SortOrder = 2 },
            new() { Label = "Arabic and English", SortOrder = 3 },
            new() { Label = "Enquiry inbox", SortOrder = 4 },
            new() { Label = "Email campaigns", IsIncluded = false, SortOrder = 5 },
            new() { Label = "Custom domain", IsIncluded = false, SortOrder = 6 }
        }
    };
    var growth = new Plan
    {
        Code = "growth", Name = "Growth", SortOrder = 2,
        Description = "A team selling every day, with reporting.",
        PriceEgp = 7900, PriceUsd = 159, IntervalMonths = 1,
        MaxProperties = 500, MaxProjects = 40, MaxUsers = 15, MaxStorageMb = 50000, MaxLanguages = 5,
        AllowsCampaigns = true, AllowsCustomDomain = true,
        Features = new List<PlanFeature>
        {
            new() { Label = "Everything in Starter", SortOrder = 1 },
            new() { Label = "Five languages with RTL", SortOrder = 2 },
            new() { Label = "Roles, permissions and reports", SortOrder = 3 },
            new() { Label = "Email campaigns with unsubscribe", SortOrder = 4 },
            new() { Label = "Custom domain", SortOrder = 5 },
            new() { Label = "Dedicated database", IsIncluded = false, SortOrder = 6 }
        }
    };
    var scale = new Plan
    {
        Code = "scale", Name = "Scale", SortOrder = 3,
        Description = "Several branches, heavy media, your own database.",
        PriceEgp = 19900, PriceUsd = 399, IntervalMonths = 1,
        MaxProperties = 5000, MaxProjects = 200, MaxUsers = 60, MaxStorageMb = 250000, MaxLanguages = 12,
        AllowsCampaigns = true, AllowsCustomDomain = true,
        Features = new List<PlanFeature>
        {
            new() { Label = "Everything in Growth", SortOrder = 1 },
            new() { Label = "Dedicated database per tenant", SortOrder = 2 },
            new() { Label = "Branch level reporting", SortOrder = 3 },
            new() { Label = "Priority support", SortOrder = 4 },
            new() { Label = "Onboarding and data import", SortOrder = 5 }
        }
    };

        db.Plans.AddRange(starter, growth, scale);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Reference data created: {PlanCount} plans", 3);
    }
}
