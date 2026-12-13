using Enhance.Api.Infrastructure;
using Enhance.Api.Infrastructure.Storage;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The local store turns a key into a path, so the key is the only thing standing between a stored address and a file
/// outside the media root. The delete refuses a key that climbs out and does it as a no-op, because the caller is a
/// cleanup behind an upload that has already succeeded: an orphaned file is the smaller problem, and a delete that
/// reached the wrong file is the larger one.
/// </summary>
public sealed class StorageKeyTests : IDisposable
{
    private readonly string _contentRoot;
    private readonly LocalStorageService _storage;

    public StorageKeyTests()
    {
        _contentRoot = Path.Combine(Path.GetTempPath(), "storage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_contentRoot);
        _storage = new LocalStorageService(
            Options.Create(new StorageOptions { LocalRoot = "media", PublicBaseUrl = "http://localhost" }),
            new HostEnvironment(_contentRoot));
    }

    public void Dispose()
    {
        try { Directory.Delete(_contentRoot, recursive: true); } catch { /* a leftover temp folder is not a test failure */ }
    }

    [Fact]
    public async Task A_key_that_climbs_out_of_the_root_deletes_nothing()
    {
        var victim = Path.Combine(_contentRoot, "victim.txt");
        await File.WriteAllTextAsync(victim, "not the store's to remove");

        await _storage.DeleteAsync("../victim.txt");
        await _storage.DeleteAsync("media/../../victim.txt");
        await _storage.DeleteAsync("/../victim.txt");

        Assert.True(File.Exists(victim), "a key with a parent segment reached a file outside the media root");
    }

    [Fact]
    public async Task A_plain_key_still_deletes_its_own_file()
    {
        var key = $"avatars/{Guid.NewGuid():N}/picture.webp";
        await using (var content = new MemoryStream(new byte[] { 1, 2, 3 }))
            await _storage.SaveAsync(content, key, "image/webp");

        var path = Path.Combine(_contentRoot, "media", key.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(path), "the file was not saved where the key says");

        await _storage.DeleteAsync(key);
        Assert.False(File.Exists(path), "a plain key no longer deletes its file");
    }

    private sealed class HostEnvironment(string contentRoot) : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "Enhance.Api.Tests";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = contentRoot;
        public string EnvironmentName { get; set; } = "Test";
        public string ContentRootPath { get; set; } = contentRoot;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
