using Microsoft.Extensions.Options;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace Enhance.Api.Infrastructure.Media;

public sealed record ImageVariantResult(string Label, int Width, int Height, byte[] Bytes, string ContentType);

public sealed record ImageProcessResult(int Width, int Height, string Lqip, IReadOnlyList<ImageVariantResult> Variants);

public sealed class ImagePipeline
{
    private static readonly Dictionary<int, string> Labels = new()
    {
        [400] = "thumb",
        [800] = "card",
        [1200] = "wide",
        [1600] = "hero",
        [2400] = "full"
    };

    private readonly MediaOptions _options;

    public ImagePipeline(IOptions<MediaOptions> options) => _options = options.Value;

    /// <summary>
    /// Re-encodes any accepted image as WebP. The stored original goes through this, so no JPEG or PNG
    /// is written to disk even for the file the client sent; the renditions are WebP already.
    /// </summary>
    public async Task<MemoryStream> ToWebpAsync(Stream input, CancellationToken ct = default)
    {
        if (input.CanSeek) input.Position = 0;
        using var image = await Image.LoadAsync(input, ct);
        image.Mutate(x => x.AutoOrient());

        var output = new MemoryStream();
        await image.SaveAsync(output, new WebpEncoder { Quality = _options.WebpQuality }, ct);
        output.Position = 0;
        return output;
    }

    public async Task<ImageProcessResult> ProcessAsync(Stream input, CancellationToken ct = default)
    {
        using var image = await Image.LoadAsync(input, ct);
        image.Mutate(x => x.AutoOrient());

        var originalWidth = image.Width;
        var originalHeight = image.Height;
        var variants = new List<ImageVariantResult>();

        foreach (var target in _options.ImageWidths.Distinct().OrderBy(w => w))
        {
            var width = Math.Min(target, originalWidth);
            var height = (int)Math.Round(originalHeight * (width / (double)originalWidth));
            if (height < 1) height = 1;

            using var resized = image.Clone(x => x.Resize(new ResizeOptions
            {
                Size = new Size(width, height),
                Mode = ResizeMode.Max,
                Sampler = KnownResamplers.Lanczos3
            }));

            using var buffer = new MemoryStream();
            await resized.SaveAsync(buffer, new WebpEncoder { Quality = _options.WebpQuality }, ct);
            var label = Labels.TryGetValue(target, out var known) ? known : $"w{target}";
            variants.Add(new ImageVariantResult(label, width, height, buffer.ToArray(), "image/webp"));
        }

        var lqip = await CreateLqipAsync(image, ct);
        return new ImageProcessResult(originalWidth, originalHeight, lqip, variants);
    }

    private static async Task<string> CreateLqipAsync(Image image, CancellationToken ct)
    {
        var width = Math.Min(24, image.Width);
        var height = Math.Max(1, (int)Math.Round(image.Height * (width / (double)image.Width)));
        using var tiny = image.Clone(x => x.Resize(width, height));
        using var buffer = new MemoryStream();
        await tiny.SaveAsync(buffer, new WebpEncoder { Quality = 40 }, ct);
        return $"data:image/webp;base64,{Convert.ToBase64String(buffer.ToArray())}";
    }

    public static async Task<byte[]> CreatePlaceholderAsync(int width, int height, string seed, CancellationToken ct = default)
    {
        var hash = Math.Abs(seed.GetHashCode());
        var accent = (hash % 3) switch
        {
            0 => new Rgba32(196, 151, 58),
            1 => new Rgba32(122, 140, 132),
            _ => new Rgba32(150, 126, 106)
        };

        var baseTop = new Rgba32(12, 14, 18);
        var baseBottom = new Rgba32(28, 31, 38);
        var glowX = 0.25f + (hash % 45) / 100f;
        var glowY = 0.30f + (hash % 25) / 100f;
        var glowRadius = 0.55f;

        using var image = new Image<Rgba32>(width, height);
        image.ProcessPixelRows(accessor =>
        {
            for (var y = 0; y < accessor.Height; y++)
            {
                var row = accessor.GetRowSpan(y);
                var t = y / (float)Math.Max(1, height - 1);
                var baseColor = new Rgba32(
                    (byte)(baseTop.R + (baseBottom.R - baseTop.R) * t),
                    (byte)(baseTop.G + (baseBottom.G - baseTop.G) * t),
                    (byte)(baseTop.B + (baseBottom.B - baseTop.B) * t));

                for (var x = 0; x < row.Length; x++)
                {
                    var nx = (x / (float)width - glowX) / glowRadius;
                    var ny = (y / (float)height - glowY) / glowRadius;
                    var distance = nx * nx + ny * ny;
                    var glow = Math.Max(0f, 1f - distance);
                    var amount = glow * glow * 0.55f;
                    row[x] = new Rgba32(
                        (byte)(baseColor.R + (accent.R - baseColor.R) * amount),
                        (byte)(baseColor.G + (accent.G - baseColor.G) * amount),
                        (byte)(baseColor.B + (accent.B - baseColor.B) * amount));
                }
            }
        });

        using var buffer = new MemoryStream();
        await image.SaveAsync(buffer, new WebpEncoder { Quality = 85 }, ct);
        return buffer.ToArray();
    }
}
