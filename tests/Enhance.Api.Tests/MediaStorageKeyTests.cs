using Enhance.Api.Infrastructure.Storage;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Enhance.Api.Tests;

public sealed class MediaStorageKeyTests
{
    [Fact]
    public void A_store_url_cannot_be_used_as_a_storage_key()
    {
        var error = Assert.Throws<InvalidMediaStorageKeyException>(
            () => MediaStorageKey.EnsureRelative("https://ik.imagekit.io/account/projects/asset.webp"));

        Assert.Contains("absolute URL", error.Message);
    }

    [Theory]
    [InlineData("workspace/projects/asset.webp")]
    [InlineData("/workspace/projects/asset.webp")]
    public void Relative_and_root_relative_storage_paths_are_allowed(string key) =>
        MediaStorageKey.EnsureRelative(key);

    [Fact]
    public async Task An_invalid_key_deletes_the_accepted_object_then_rejects_the_write()
    {
        var store = new FakeMediaStore("https://ik.imagekit.io/account/asset.webp");

        var error = await Assert.ThrowsAsync<InvalidMediaStorageKeyException>(() => MediaStoreWriter.SaveAsync(
            store, new MemoryStream(), "workspace/asset.webp", "image/webp", new RecordingLogger(), CancellationToken.None));

        Assert.Contains("absolute URL", error.Message);
        Assert.True(store.DeleteCalled);
    }

    [Fact]
    public async Task A_failed_cleanup_is_logged_without_replacing_the_invalid_key_rejection()
    {
        var store = new FakeMediaStore("https://ik.imagekit.io/account/asset.webp", failDelete: true);
        var logger = new RecordingLogger();

        var error = await Assert.ThrowsAsync<InvalidMediaStorageKeyException>(() => MediaStoreWriter.SaveAsync(
            store, new MemoryStream(), "workspace/asset.webp", "image/webp", logger, CancellationToken.None));

        Assert.Contains("absolute URL", error.Message);
        Assert.True(store.DeleteCalled);
        Assert.Contains(logger.Warnings, warning => warning.Contains("invalid storage key", StringComparison.OrdinalIgnoreCase));
    }

    private sealed class FakeMediaStore(string filePath, bool failDelete = false) : IMediaStore
    {
        public bool DeleteCalled { get; private set; }
        public string Name => "test";
        public string Url(string path) => $"https://example.test/{path}";

        public Task<StoredMedia> SaveAsync(Stream content, string path, string contentType, CancellationToken ct = default) =>
            Task.FromResult(new StoredMedia(filePath, "https://ik.imagekit.io/account/asset.webp", "file-id"));

        public Task DeleteAsync(string? fileId, string path, CancellationToken ct = default)
        {
            DeleteCalled = true;
            if (failDelete) throw new InvalidOperationException("fake delete failure");
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<string> Warnings { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Warning) Warnings.Add(formatter(state, exception));
        }
    }
}
