using ImageMagick;
using Microsoft.Extensions.Options;

namespace Enhance.Api.Infrastructure.Media;

public sealed record ImageVariantResult(string Label, int Width, int Height, byte[] Bytes, string ContentType);

public sealed record ImageProcessResult(int Width, int Height, string Lqip, IReadOnlyList<ImageVariantResult> Variants);

/// <summary>
/// Every image is decoded and re-encoded as WebP before it is stored, and the renditions come from the same
/// decode. Magick.NET (Apache 2.0) does the work: it keeps every format the product accepts, including TIFF,
/// and it applies EXIF orientation and colour profiles the way a photo expects.
/// </summary>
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
        var bytes = await ReadAllAsync(input, ct);

        using var image = new MagickImage(bytes);
        image.AutoOrient();

        var output = new MemoryStream(ToWebp(image, _options.WebpQuality));
        output.Position = 0;
        return output;
    }

    public async Task<ImageProcessResult> ProcessAsync(Stream input, CancellationToken ct = default)
    {
        if (input.CanSeek) input.Position = 0;
        var bytes = await ReadAllAsync(input, ct);

        using var image = new MagickImage(bytes);
        image.AutoOrient();

        var originalWidth = (int)image.Width;
        var originalHeight = (int)image.Height;
        var variants = new List<ImageVariantResult>();

        foreach (var target in _options.ImageWidths.Distinct().OrderBy(w => w))
        {
            var width = Math.Min(target, originalWidth);
            var height = (int)Math.Round(originalHeight * (width / (double)originalWidth));
            if (height < 1) height = 1;

            using var resized = image.Clone();
            resized.FilterType = FilterType.Lanczos;
            resized.Resize(new MagickGeometry((uint)width, (uint)height) { IgnoreAspectRatio = true });

            var label = Labels.TryGetValue(target, out var known) ? known : $"w{target}";
            variants.Add(new ImageVariantResult(label, width, height, ToWebp(resized, _options.WebpQuality), "image/webp"));
        }

        var lqip = CreateLqip(image);
        return new ImageProcessResult(originalWidth, originalHeight, lqip, variants);
    }

    private static string CreateLqip(IMagickImage<byte> image)
    {
        var width = Math.Min(24, (int)image.Width);
        var height = Math.Max(1, (int)Math.Round(image.Height * (width / (double)image.Width)));
        using var tiny = image.Clone();
        tiny.FilterType = FilterType.Lanczos;
        tiny.Resize(new MagickGeometry((uint)width, (uint)height) { IgnoreAspectRatio = true });
        return $"data:image/webp;base64,{Convert.ToBase64String(ToWebp(tiny, 40))}";
    }

    public static Task<byte[]> CreatePlaceholderAsync(int width, int height, string seed, CancellationToken ct = default)
    {
        var hash = Math.Abs(seed.GetHashCode());
        var accent = (hash % 3) switch
        {
            0 => (R: 196, G: 151, B: 58),
            1 => (R: 122, G: 140, B: 132),
            _ => (R: 150, G: 126, B: 106)
        };

        var baseTop = (R: 12, G: 14, B: 18);
        var baseBottom = (R: 28, G: 31, B: 38);
        var glowX = 0.25f + (hash % 45) / 100f;
        var glowY = 0.30f + (hash % 25) / 100f;
        const float glowRadius = 0.55f;

        // Painted small and scaled up: the gradient is smooth either way and this keeps the loop cheap.
        var paintWidth = Math.Min(200, width);
        var paintHeight = Math.Max(1, (int)Math.Round(height * (paintWidth / (double)width)));

        using var image = new MagickImage(MagickColors.Black, (uint)paintWidth, (uint)paintHeight);
        using (var pixels = image.GetPixels())
        {
            for (var y = 0; y < paintHeight; y++)
            {
                var t = y / (float)Math.Max(1, paintHeight - 1);
                var baseColor = (
                    R: (byte)(baseTop.R + (baseBottom.R - baseTop.R) * t),
                    G: (byte)(baseTop.G + (baseBottom.G - baseTop.G) * t),
                    B: (byte)(baseTop.B + (baseBottom.B - baseTop.B) * t));

                for (var x = 0; x < paintWidth; x++)
                {
                    var nx = (x / (float)paintWidth - glowX) / glowRadius;
                    var ny = (y / (float)paintHeight - glowY) / glowRadius;
                    var distance = nx * nx + ny * ny;
                    var glow = Math.Max(0f, 1f - distance);
                    var amount = glow * glow * 0.55f;
                    var value = new byte[]
                    {
                        (byte)(baseColor.R + (accent.R - baseColor.R) * amount),
                        (byte)(baseColor.G + (accent.G - baseColor.G) * amount),
                        (byte)(baseColor.B + (accent.B - baseColor.B) * amount)
                    };
                    pixels.SetPixel(x, y, value);
                }
            }
        }

        if (paintWidth != width || paintHeight != height)
        {
            image.FilterType = FilterType.Lanczos;
            image.Resize(new MagickGeometry((uint)width, (uint)height) { IgnoreAspectRatio = true });
        }

        return Task.FromResult(ToWebp(image, 85));
    }

    private static byte[] ToWebp(IMagickImage<byte> image, int quality)
    {
        image.Format = MagickFormat.WebP;
        image.Quality = (uint)quality;
        return image.ToByteArray();
    }

    private static async Task<byte[]> ReadAllAsync(Stream input, CancellationToken ct)
    {
        if (input is MemoryStream memory) return memory.ToArray();
        using var buffer = new MemoryStream();
        await input.CopyToAsync(buffer, ct);
        return buffer.ToArray();
    }
}
