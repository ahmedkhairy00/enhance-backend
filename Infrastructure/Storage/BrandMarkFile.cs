using System.Security.Cryptography;

namespace Enhance.Api.Infrastructure.Storage;

/// <summary>
/// Keeps the stored copy of the brand mark equal to the one the build ships.
///
/// A copy-only-when-missing rule leaves every host that has already started once holding the first version of the file
/// for ever, which is how a corrected mark never reaches production. So the two files are compared by their SHA-256 and
/// the stored one is replaced only when the bytes really differ, which also keeps a restart from rewriting the file on
/// every boot.
/// </summary>
public static class BrandMarkFile
{
    /// <summary>Copies the shipped file over the stored one when they differ. True when it wrote.</summary>
    public static async Task<bool> EnsureAsync(string shippedPath, string storedPath, CancellationToken ct = default)
    {
        if (!File.Exists(shippedPath)) return false;

        if (File.Exists(storedPath) && await SameBytesAsync(shippedPath, storedPath, ct)) return false;

        Directory.CreateDirectory(Path.GetDirectoryName(storedPath)!);
        File.Copy(shippedPath, storedPath, overwrite: true);
        return true;
    }

    /// <summary>
    /// A short fingerprint of the file's bytes, for putting on the end of its URL. The mark is served with a week-long
    /// cache and mail clients proxy images through their own, so a corrected file behind an unchanged URL can show the
    /// old picture for days. A suffix that changes with the bytes gives every new message a new address, while the
    /// messages already sent keep the address they were sent with.
    /// </summary>
    public static async Task<string> VersionAsync(string path, CancellationToken ct = default)
    {
        await using var file = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(file, ct);
        return Convert.ToHexString(hash)[..8].ToLowerInvariant();
    }

    /// <summary>True when the two files hold exactly the same bytes.</summary>
    public static async Task<bool> SameBytesAsync(string leftPath, string rightPath, CancellationToken ct = default)
    {
        await using var left = File.OpenRead(leftPath);
        await using var right = File.OpenRead(rightPath);
        if (left.Length != right.Length) return false;

        var leftHash = await SHA256.HashDataAsync(left, ct);
        var rightHash = await SHA256.HashDataAsync(right, ct);
        return leftHash.AsSpan().SequenceEqual(rightHash);
    }
}
