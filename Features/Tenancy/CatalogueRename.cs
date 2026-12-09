using Enhance.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Tenancy;

/// <summary>
/// The seeded catalogue used to carry real Egyptian development names (Palm Hills, Mivida, Hyde Park, Hacienda Bay,
/// Waterway, Zayed Regency) as if they were a brokerage's own stock. They are somebody else's brands, so the seed now
/// writes invented compounds instead, and this pass moves a database that was seeded before the change onto the new
/// names.
///
/// It rewrites a field only when the stored value is still exactly the seed's own old text. A property whose name,
/// district or description somebody has edited is left alone, and the count of what it left alone is logged, because
/// a rename that quietly overwrote a person's words would be worse than the brand problem it fixes.
/// </summary>
public static class CatalogueRename
{
    /// <summary>The switch this pass lives behind. Read in <see cref="SeedPipeline"/>.</summary>
    public const string ConfigKey = "Seed:CatalogueRename";

    private static readonly (string Old, string New)[] Renames =
    {
        ("Palm Hills Villa", "Amber Grove Villa"),
        ("Palm Hills", "Amber Grove"),
        ("Mivida Townhouse", "Cedar Line Townhouse"),
        ("A four-bedroom townhouse in Mivida with a private garden, covered parking and access to the community club.",
            "A four-bedroom townhouse in Cedar Line with a private garden, covered parking and access to the community club."),
        ("Mivida", "Cedar Line"),
        ("Hyde Park Duplex", "North Fern Duplex"),
        ("Hyde Park", "North Fern"),
        ("Hacienda Bay Chalet", "Saltwind Bay Chalet"),
        ("Hacienda Bay", "Saltwind Bay"),
        ("Waterway Apartment", "Marigold Walk Apartment"),
        ("A three-bedroom apartment overlooking the Waterway promenade, with a shared pool and gym.",
            "A three-bedroom apartment overlooking the Marigold Walk promenade, with a shared pool and gym."),
        ("Waterway", "Marigold Walk"),
        ("Zayed Regency Villa", "Sunstone Park Villa"),
        ("Zayed Regency", "Sunstone Park"),

        // The Arabic rows the seed wrote beside them.
        ("فيلا بالم هيلز", "فيلا أمبر جروف"),
        ("تاون هاوس ميفيدا", "تاون هاوس سيدر لاين"),
        ("دوبلكس هايد بارك", "دوبلكس نورث فيرن"),
        ("شاليه هاسيندا باي", "شاليه سولت ويند باي"),
        ("شقة ووتر واي", "شقة ماريجولد ووك"),
        ("شقة تلات غرف على كورنيش الووتر واي، بحمام سباحة وصالة جيم مشتركة.",
            "شقة تلات غرف على كورنيش ماريجولد ووك، بحمام سباحة وصالة جيم مشتركة."),
        ("فيلا زايد ريجنسي", "فيلا صن ستون بارك")
    };

    private sealed record Report(int Properties, int Rewritten, int LeftAlone);

    public static async Task RunAsync(AppDbContext db, ILogger logger, CancellationToken ct = default)
    {
        var properties = await db.Properties.IgnoreQueryFilters().ToListAsync(ct);
        if (properties.Count == 0)
        {
            logger.LogInformation("Catalogue rename: no properties to read.");
            return;
        }

        var keys = properties.Select(p => p.Id.ToString()).ToList();
        var translations = await db.Translations.IgnoreQueryFilters()
            .Where(t => t.Namespace == "property" && keys.Contains(t.EntityKey))
            .ToListAsync(ct);

        var rewritten = 0;
        var leftAlone = 0;

        string? Replace(string? stored, out bool changed)
        {
            changed = false;
            if (string.IsNullOrWhiteSpace(stored)) return stored;
            foreach (var (old, @new) in Renames)
            {
                if (!string.Equals(stored.Trim(), old, StringComparison.Ordinal)) continue;
                changed = true;
                return @new;
            }
            return stored;
        }

        foreach (var property in properties)
        {
            var title = Replace(property.Title, out var titleChanged);
            var district = Replace(property.District, out var districtChanged);
            var description = Replace(property.Description, out var descriptionChanged);

            if (titleChanged) property.Title = title!;
            if (districtChanged) property.District = district;
            if (descriptionChanged) property.Description = description;
            if (titleChanged || districtChanged || descriptionChanged) rewritten++;

            // The translated name moves only when the English one was still the seed's. If somebody renamed the
            // property themselves, their Arabic row stays exactly as they wrote it: renaming one half of a record
            // would leave them with two names for one listing.
            if (!titleChanged && !descriptionChanged) continue;
            foreach (var row in translations.Where(t => t.EntityKey == property.Id.ToString()
                                                         && (t.Field == "title" || t.Field == "description")))
            {
                var value = Replace(row.Value, out var changed);
                if (!changed) continue;
                row.Value = value ?? row.Value;
                rewritten++;
            }
        }

        // A translated name still holding one of the old names belongs to a property somebody renamed themselves.
        leftAlone = translations.Count(t => t.Field == "title"
                                            && Renames.Any(r => string.Equals(t.Value?.Trim(), r.Old, StringComparison.Ordinal)));

        await db.SaveChangesAsync(ct);
        logger.LogInformation(
            "Catalogue rename: {Properties} properties read, {Rewritten} names and descriptions rewritten, {LeftAlone} translated names left alone because somebody wrote their own.",
            properties.Count, rewritten, leftAlone);
    }
}
