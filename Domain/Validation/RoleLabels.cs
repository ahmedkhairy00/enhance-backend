namespace Enhance.Api.Domain.Validation;

/// <summary>
/// The platform role is stored as <c>PlatformOwner</c> and read as <c>SuperAdmin</c>. The identifier stays: renaming
/// it would mean migrating identity rows, every component default keyed to it, and every deployment's data, for a
/// word. The label is what a person sees, and it is served with the roles so no screen has to hardcode it.
/// </summary>
public static class RoleLabels
{
    public const string PlatformOwner = "PlatformOwner";
    public const string PlatformOwnerLabel = "SuperAdmin";

    public static string Of(string? role) =>
        string.Equals(role, PlatformOwner, StringComparison.OrdinalIgnoreCase) ? PlatformOwnerLabel : role ?? string.Empty;

    public static string[] Of(IEnumerable<string> roles) => roles.Select(Of).ToArray();

    /// <summary>
    /// The product's order, most powerful first. A person may hand out only what sits strictly below his own role, so
    /// a manager can create a broker and can never create another manager or an admin.
    /// </summary>
    public static int Rank(string? role) => role?.ToLowerInvariant() switch
    {
        "platformowner" => 0,
        "admin" => 1,
        "manager" => 2,
        "sales" => 3,
        "editor" => 4,
        _ => 5
    };

    /// <summary>The highest rank a person holds: the smallest number among his roles.</summary>
    public static int HighestRank(IEnumerable<string> roles) => roles.Select(Rank).DefaultIfEmpty(int.MaxValue).Min();

    /// <summary>
    /// The roles each role may hand out, written down rather than derived from the rank order. A manager holding the
    /// create grant adds brokers (Sales) and nothing else: Editor is a content role and is not one of the people he was
    /// given the ability to add, and Manager and Admin are his own level or above. The rank comparison below stays as
    /// the second line of defence.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string[]> Creatable =
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["PlatformOwner"] = ["Admin", "Manager", "Sales", "Editor", "Customer"],
            ["Admin"] = ["Manager", "Sales", "Editor", "Customer"],
            ["Manager"] = ["Sales"]
        };

    /// <summary>The roles this person may hand out, from the most powerful role he holds.</summary>
    public static string[] CreatableBy(IEnumerable<string> roles) =>
        roles.OrderBy(Rank)
            .Select(role => Creatable.TryGetValue(role, out var set) ? set : [])
            .FirstOrDefault(set => set.Length > 0) ?? [];

    /// <summary>True when a person holding these roles may hand out that role: only what sits below his own.</summary>
    public static bool MayGrant(IEnumerable<string> roles, string? targetRole) => Rank(targetRole) > HighestRank(roles);

    /// <summary>Every role with the name it is stored under and the name people read, in the product's order.</summary>
    public static IReadOnlyList<RoleLabelDto> All() =>
        RuleSet.Roles.Append(PlatformOwner).Select(role => new RoleLabelDto(role, Of(role))).ToList();
}

public sealed record RoleLabelDto(string Name, string Label);
