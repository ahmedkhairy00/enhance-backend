using System.Reflection;

namespace Enhance.Api.Infrastructure;

/// <summary>
/// Which build this process is. The commit and the moment of the build are written into the assembly while it is
/// built (<c>Enhance.Api.csproj</c>, target <c>ReadBuildStamp</c>), so a host answers "which build are you running?"
/// from the thing that is actually running rather than from a deployment record, a file on disk, or a setting in the
/// panel that somebody has to keep true.
///
/// A fact that cannot be known is the word "unknown", never an empty string and never a null: this project leaves
/// nulls out of its answers, so a missing commit would disappear from the JSON and read as a field the API never had.
/// </summary>
public static class BuildInfo
{
    /// <summary>
    /// What a build with no repository behind it says: a zip of the tree, a machine without the history, or a build
    /// that was told the commit itself. It is a value on purpose, so "I do not know" is legible rather than absent.
    /// </summary>
    public const string Unknown = "unknown";

    private static readonly Assembly Self = typeof(BuildInfo).Assembly;

    /// <summary>The commit the assembly was built from, as the build saw it.</summary>
    public static string Commit { get; } = Metadata("Commit");

    /// <summary>When the assembly was built, in UTC, in the form the build wrote down.</summary>
    public static string BuiltAtUtc { get; } = Metadata("BuiltAtUtc");

    /// <summary>The assembly's own version: the same number <c>/api/health</c> reports.</summary>
    public static string Version { get; } = Self.GetName().Version?.ToString() ?? "1.0.0";

    private static string Metadata(string key)
    {
        var value = Self.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == key)?.Value;
        return string.IsNullOrWhiteSpace(value) ? Unknown : value.Trim();
    }
}
