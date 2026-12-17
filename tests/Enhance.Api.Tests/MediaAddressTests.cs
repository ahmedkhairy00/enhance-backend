using Enhance.Api.Domain;
using Enhance.Api.Infrastructure;
using Enhance.Api.Infrastructure.Storage;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The address a picture is read from survives the media store changing underneath it. A row that carries its own
/// address is served from it, because the store that holds the bytes is the only thing that knows where they are
/// served from. A row that carries only a path - every picture uploaded before the store moved - resolves through
/// the local store exactly as it did before the move. Both halves are pinned here: the fallback is what keeps a live
/// site's existing images working, and the row's own address is the branch that must win when both are present.
/// </summary>
public sealed class MediaAddressTests : IDisposable
{
    private const string PublicBase = "https://enahnce.runasp.net";
    private const string Key = "properties/19c14732-2555-43a3-9474-0ec1d17b819f/5cb926ee-983d-4879-a0b8-9f245230a4f2/original.webp";
    private const string ImageKit = "https://ik.imagekit.io/lhzdndsnw";

    private readonly string _contentRoot;
    private readonly LocalStorageService _storage;

    public MediaAddressTests()
    {
        _contentRoot = Path.Combine(Path.GetTempPath(), "media-address-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_contentRoot);
        _storage = new LocalStorageService(
            Options.Create(new StorageOptions { LocalRoot = "storage", PublicBaseUrl = PublicBase }),
            new HostEnvironment(_contentRoot));
    }

    public void Dispose()
    {
        try { Directory.Delete(_contentRoot, recursive: true); } catch { /* a leftover temp folder is not a test failure */ }
    }

    [Fact]
    public void A_row_with_no_address_of_its_own_resolves_through_the_local_store()
    {
        var asset = new MediaAsset { StorageKey = Key, StorageUrl = null };

        Assert.Equal($"{PublicBase}/media/{Key}", MediaAddress.Of(asset, _storage));
    }

    [Fact]
    public void A_row_that_carries_its_own_address_is_served_from_it()
    {
        var own = $"{ImageKit}/enahnce/{Key}";
        var asset = new MediaAsset { StorageKey = Key, StorageUrl = own };

        var address = MediaAddress.Of(asset, _storage);

        Assert.Equal(own, address);
        Assert.DoesNotContain("/media/", address);
    }

    [Fact]
    public void An_address_that_is_only_whitespace_is_no_address()
    {
        var asset = new MediaAsset { StorageKey = Key, StorageUrl = "   " };

        Assert.Equal($"{PublicBase}/media/{Key}", MediaAddress.Of(asset, _storage));
    }

    [Fact]
    public void A_variant_follows_the_same_rule()
    {
        var thumb = Key.Replace("original.webp", "thumb.webp");
        var own = $"{ImageKit}/enahnce/{thumb}";

        Assert.Equal($"{PublicBase}/media/{thumb}",
            MediaAddress.Of(new MediaVariant { Label = "thumb", StorageKey = thumb, StorageUrl = null }, _storage));
        Assert.Equal(own,
            MediaAddress.Of(new MediaVariant { Label = "thumb", StorageKey = thumb, StorageUrl = own }, _storage));
    }

    [Fact]
    public void A_poster_falls_back_to_its_key_and_is_null_when_it_has_neither()
    {
        var poster = Key.Replace("original.webp", "poster.webp");
        var own = $"{ImageKit}/enahnce/{poster}";

        Assert.Equal($"{PublicBase}/media/{poster}",
            MediaAddress.Poster(new MediaAsset { Kind = MediaKind.Video, StorageKey = Key, PosterKey = poster }, _storage));
        Assert.Equal(own,
            MediaAddress.Poster(new MediaAsset { Kind = MediaKind.Video, StorageKey = Key, PosterKey = poster, PosterUrl = own }, _storage));
        Assert.Null(MediaAddress.Poster(new MediaAsset { Kind = MediaKind.Video, StorageKey = Key }, _storage));
    }

    [Fact]
    public void No_asset_is_no_address()
    {
        Assert.Null(MediaAddress.Of((MediaAsset?)null, _storage));
        Assert.Null(MediaAddress.Poster(null, _storage));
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
