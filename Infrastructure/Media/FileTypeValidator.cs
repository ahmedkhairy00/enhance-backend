using ImageMagick;

namespace Enhance.Api.Infrastructure.Media;

public sealed record SniffedType(string Mime, string Kind, string Extension);

/// <summary>
/// Checks what a file actually is, not what its name says. The extension is never trusted:
/// the header bytes must match the claimed content type, and an image must decode.
/// </summary>
public static class FileTypeValidator
{
    public static SniffedType? Sniff(ReadOnlySpan<byte> head)
    {
        if (head.Length >= 3 && head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF)
            return new SniffedType("image/jpeg", "image", ".jpg");
        if (head.Length >= 8 && head[0] == 0x89 && head[1] == 0x50 && head[2] == 0x4E && head[3] == 0x47)
            return new SniffedType("image/png", "image", ".png");
        if (head.Length >= 6 && head[0] == 0x47 && head[1] == 0x49 && head[2] == 0x46)
            return new SniffedType("image/gif", "image", ".gif");
        if (head.Length >= 12 && head[0] == 0x52 && head[1] == 0x49 && head[2] == 0x46 && head[3] == 0x46 &&
            head[8] == 0x57 && head[9] == 0x45 && head[10] == 0x42 && head[11] == 0x50)
            return new SniffedType("image/webp", "image", ".webp");
        if (head.Length >= 2 && head[0] == 0x42 && head[1] == 0x4D)
            return new SniffedType("image/bmp", "image", ".bmp");
        if (head.Length >= 4 && ((head[0] == 0x49 && head[1] == 0x49 && head[2] == 0x2A && head[3] == 0x00) ||
                                 (head[0] == 0x4D && head[1] == 0x4D && head[2] == 0x00 && head[3] == 0x2A)))
            return new SniffedType("image/tiff", "image", ".tiff");
        if (head.Length >= 12 && head[4] == 0x66 && head[5] == 0x74 && head[6] == 0x79 && head[7] == 0x70)
        {
            var brand = System.Text.Encoding.ASCII.GetString(head.Slice(8, 4));
            return brand switch
            {
                "qt  " => new SniffedType("video/quicktime", "video", ".mov"),
                "heic" or "heix" or "mif1" => new SniffedType("image/heic", "image", ".heic"),
                "avif" => new SniffedType("image/avif", "image", ".avif"),
                _ => new SniffedType("video/mp4", "video", ".mp4")
            };
        }
        if (head.Length >= 4 && head[0] == 0x1A && head[1] == 0x45 && head[2] == 0xDF && head[3] == 0xA3)
            return new SniffedType("video/webm", "video", ".webm");
        if (head.Length >= 4 && head[0] == 0x25 && head[1] == 0x50 && head[2] == 0x44 && head[3] == 0x46)
            return new SniffedType("application/pdf", "document", ".pdf");
        return null;
    }

    private static readonly Dictionary<string, string[]> Equivalents = new(StringComparer.OrdinalIgnoreCase)
    {
        ["image/jpg"] = new[] { "image/jpeg" },
        ["image/pjpeg"] = new[] { "image/jpeg" },
        ["video/x-m4v"] = new[] { "video/mp4" },
        ["video/mov"] = new[] { "video/quicktime" },
        ["video/x-matroska"] = new[] { "video/webm" }
    };

    /// <summary>Returns null when the file is what it claims to be, otherwise a message naming what was found.</summary>
    public static async Task<string?> ValidateAsync(Stream stream, string claimedContentType, CancellationToken ct = default)
    {
        if (!stream.CanSeek) return "The upload stream must be seekable to be validated.";

        var start = stream.Position;
        var head = new byte[32];
        var read = await stream.ReadAsync(head.AsMemory(0, head.Length), ct);
        stream.Position = start;

        var sniffed = Sniff(head.AsSpan(0, read));
        if (sniffed is null)
            return "The file content is not a supported image or video, whatever its name says.";

        var claimed = (claimedContentType ?? string.Empty).Split(';')[0].Trim().ToLowerInvariant();
        if (claimed.Length > 0)
        {
            var accepted = Equivalents.TryGetValue(claimed, out var aliases) ? aliases : new[] { claimed };
            if (!accepted.Contains(sniffed.Mime, StringComparer.OrdinalIgnoreCase) &&
                !(claimed == "application/octet-stream"))
                return $"The file claims to be {claimed} but its content is {sniffed.Mime}.";
        }

        if (sniffed.Kind == "image")
        {
            try
            {
                // Header-only read: proves the bytes parse as the image format the signature claims.
                var info = new MagickImageInfo(stream);
                if (info.Width == 0 || info.Height == 0) return "The image could not be read.";
            }
            catch (Exception)
            {
                return "The image could not be decoded, so it is not a real image file.";
            }
            finally
            {
                stream.Position = start;
            }
        }

        return null;
    }
}
