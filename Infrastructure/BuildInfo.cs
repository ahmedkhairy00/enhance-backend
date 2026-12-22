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
    /// What a build with no repository behind it used to say. It is kept for the health route's sake, but the build
    /// route no longer sends it: a field that means "I do not know" is sent as null, and a field that means something
    /// else - a message from a command that failed - is not sent at all.
    /// </summary>
    public const string Unknown = "unknown";

    private static readonly Assembly Self = typeof(BuildInfo).Assembly;

    /// <summary>
    /// The commit the assembly was built from, or null when the build could not read one.
    ///
    /// The build used to stamp whatever <c>git rev-parse HEAD</c> printed, and on a host without git on its PATH that
    /// is the shell's complaint rather than a sha: the route that exists to say which build is live answered with
    /// "'git' is not recognized as an internal or external command". A commit is 40 hex characters or it is nothing.
    /// </summary>
    public static string? Commit { get; } = CommitFrom(Metadata("Commit"));

    /// <summary>When the assembly was built, in UTC, or null when the build could not stamp it.</summary>
    public static string? BuiltAtUtc { get; } = Metadata("BuiltAtUtc");

    /// <summary>
    /// The build's own version, stamped with the moment it was built so that two deploys of the same code are still
    /// two different builds. It used to be the assembly version, 1.0.0.0 on every publish, which cannot answer "is this
    /// build newer than the one I merged?".
    /// </summary>
    public static string Version { get; } =
        Metadata("BuildVersion") ?? Self.GetName().Version?.ToString() ?? "1.0.0";

    /// <summary>A 40-character sha, or null. Anything else a build might stamp - a shell error, a branch name - is not
    /// a commit and is not published as one.</summary>
    public static string? CommitFrom(string? stamped)
    {
        if (string.IsNullOrWhiteSpace(stamped)) return null;
        var trimmed = stamped.Trim();
        return trimmed.Length == 40 && trimmed.All(Uri.IsHexDigit) ? trimmed : null;
    }

    private static string? Metadata(string key)
    {
        var value = Self.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == key)?.Value;
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
