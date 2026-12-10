using System.Text;

namespace Enhance.Api.Domain;

/// <summary>
/// What kind of unit a listing is, in the words the market uses rather than the seven the first form offered. The
/// values are stored as written here, lowercase and hyphenated, so a filter, a saved search and an import agree on
/// one spelling; a request may send "Ground Floor with Garden" and it lands as <c>ground-floor-with-garden</c>.
///
/// This sits next to <see cref="Property.Type"/>, which the public site has filtered on since it existed. The two
/// are not the same list: a category separates a ground-floor flat with a garden from a first-floor one, a
/// commercial unit from an administrative office, and it is the only one of the two that can say "land". Type keeps
/// its meaning so every existing link and filter still answers what it answered before.
/// </summary>
public static class PropertyCategories
{
    public const string Apartment = "apartment";
    public const string Villa = "villa";
    public const string Townhouse = "townhouse";
    public const string Duplex = "duplex";
    public const string Penthouse = "penthouse";
    public const string GroundFloorWithGarden = "ground-floor-with-garden";
    public const string Chalet = "chalet";
    public const string AdministrativeOffice = "administrative-office";
    public const string Commercial = "commercial";
    public const string Land = "land";

    public static readonly IReadOnlyList<string> All = new[]
    {
        Apartment, Villa, Townhouse, Duplex, Penthouse, GroundFloorWithGarden, Chalet, AdministrativeOffice,
        Commercial, Land
    };

    /// <summary>The list as one sentence, for a refusal that tells the caller what it may send instead.</summary>
    public static string Joined => string.Join(", ", All);

    /// <summary>
    /// The stored spelling of a category, or null when the value is not one of them. Empty means "not set", which is
    /// a real answer: every unit created before the field existed has none.
    /// </summary>
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        var lowered = value.Trim().ToLowerInvariant();
        var builder = new StringBuilder(lowered.Length);
        var lastWasDash = false;
        foreach (var character in lowered)
        {
            if (char.IsLetterOrDigit(character))
            {
                builder.Append(character);
                lastWasDash = false;
            }
            else if (!lastWasDash)
            {
                builder.Append('-');
                lastWasDash = true;
            }
        }

        var slug = builder.ToString().Trim('-');
        return All.Contains(slug) ? slug : null;
    }
}
