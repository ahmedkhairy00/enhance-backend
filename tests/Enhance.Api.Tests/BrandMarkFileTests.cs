using Enhance.Api.Infrastructure.Storage;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The mark the build ships has to replace an older copy on the host, and only when it really differs. A copy that runs
/// on every start is waste; a copy that runs only when the file is missing means a corrected mark never arrives.
/// </summary>
public sealed class BrandMarkFileTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "brandmark-" + Guid.NewGuid().ToString("N")[..8]);

    public BrandMarkFileTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public async Task A_host_with_no_copy_gets_the_shipped_file()
    {
        var shipped = Write("wwwroot/brand/mark.png", new byte[] { 1, 2, 3, 4 });
        var stored = Path.Combine(_root, "storage/brand/mark.png");

        Assert.True(await BrandMarkFile.EnsureAsync(shipped, stored));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, await File.ReadAllBytesAsync(stored));
    }

    [Fact]
    public async Task An_older_mark_on_the_host_is_replaced_by_the_shipped_one()
    {
        var shipped = Write("wwwroot/brand/mark.png", new byte[] { 9, 9, 9, 9 });
        var stored = Write("storage/brand/mark.png", new byte[] { 1, 2, 3, 4 });

        Assert.True(await BrandMarkFile.EnsureAsync(shipped, stored));
        Assert.Equal(new byte[] { 9, 9, 9, 9 }, await File.ReadAllBytesAsync(stored));
    }

    [Fact]
    public async Task The_same_file_is_not_rewritten_on_every_start()
    {
        var shipped = Write("wwwroot/brand/mark.png", new byte[] { 5, 6, 7 });
        var stored = Write("storage/brand/mark.png", new byte[] { 5, 6, 7 });

        Assert.False(await BrandMarkFile.EnsureAsync(shipped, stored));
    }

    [Fact]
    public async Task Same_length_different_bytes_still_count_as_different()
    {
        var left = Write("a.png", new byte[] { 1, 2, 3, 4 });
        var right = Write("b.png", new byte[] { 1, 2, 3, 5 });

        Assert.False(await BrandMarkFile.SameBytesAsync(left, right));
    }

    [Fact]
    public async Task The_version_follows_the_bytes_and_not_the_name()
    {
        var first = Write("a/mark.png", new byte[] { 1, 2, 3, 4 });
        var second = Write("b/mark.png", new byte[] { 1, 2, 3, 4 });
        var changed = Write("c/mark.png", new byte[] { 4, 3, 2, 1 });

        var version = await BrandMarkFile.VersionAsync(first);
        Assert.Equal(8, version.Length);
        Assert.Equal(version, await BrandMarkFile.VersionAsync(second)); // same bytes, same address
        Assert.NotEqual(version, await BrandMarkFile.VersionAsync(changed)); // new file, new address
    }
}
