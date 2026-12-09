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

    /// <summary>Every role with the name it is stored under and the name people read, in the product's order.</summary>
    public static IReadOnlyList<RoleLabelDto> All() =>
        RuleSet.Roles.Append(PlatformOwner).Select(role => new RoleLabelDto(role, Of(role))).ToList();
}

public sealed record RoleLabelDto(string Name, string Label);
