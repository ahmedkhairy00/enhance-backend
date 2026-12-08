using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Enhance.Api.Common;

public static partial class Slugger
{
    [GeneratedRegex("[^a-z0-9]+", RegexOptions.Compiled)]
    private static partial Regex NonSlug();

    public static string Create(string input, string fallback = "item")
    {
        if (string.IsNullOrWhiteSpace(input)) return fallback;
        var normalized = input.Trim().ToLowerInvariant();
        normalized = normalized.Replace("ı", "i").Replace("ş", "s").Replace("ğ", "g");
        var ascii = new string(normalized.Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            .ToArray()).Normalize(NormalizationForm.FormC);
        var slug = NonSlug().Replace(ascii, "-").Trim('-');
        return string.IsNullOrWhiteSpace(slug) ? fallback : (slug.Length > 140 ? slug[..140].Trim('-') : slug);
    }

    public static async Task<string> UniqueAsync(string baseSlug, Func<string, Task<bool>> exists)
    {
        if (!await exists(baseSlug)) return baseSlug;
        for (var i = 2; i < 200; i++)
        {
            var candidate = $"{baseSlug}-{i}";
            if (!await exists(candidate)) return candidate;
        }
        return $"{baseSlug}-{Guid.NewGuid():N}"[..Math.Min(baseSlug.Length + 9, 150)];
    }
}
