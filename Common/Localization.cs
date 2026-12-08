using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Common;

public sealed class Localizer
{
    private readonly Dictionary<string, string> _requested;
    private readonly Dictionary<string, string> _fallback;

    public string Language { get; }
    public string DefaultLanguage { get; }
    public bool IsRtl { get; }

    public static Localizer Empty { get; } = new("en", "en", false, new Dictionary<string, string>(), new Dictionary<string, string>());

    private Localizer(string language, string defaultLanguage, bool isRtl,
        Dictionary<string, string> requested, Dictionary<string, string> fallback)
    {
        Language = language;
        DefaultLanguage = defaultLanguage;
        IsRtl = isRtl;
        _requested = requested;
        _fallback = fallback;
    }

    public static async Task<Localizer> LoadAsync(AppDbContext db, string language, string defaultLanguage,
        IEnumerable<string> namespaces, CancellationToken ct = default)
    {
        var ns = namespaces.Distinct().ToArray();
        var codes = new[] { language, defaultLanguage }.Distinct().ToArray();
        var rows = await db.Translations.AsNoTracking()
            .Where(t => ns.Contains(t.Namespace) && codes.Contains(t.LanguageCode))
            .Select(t => new { t.LanguageCode, t.Namespace, t.EntityKey, t.Field, t.Value })
            .ToListAsync(ct);

        var requested = new Dictionary<string, string>();
        var fallback = new Dictionary<string, string>();
        foreach (var row in rows)
        {
            var key = Key(row.Namespace, row.EntityKey, row.Field);
            if (row.LanguageCode == language) requested[key] = row.Value;
            else fallback[key] = row.Value;
        }

        var isRtl = await db.Languages.AsNoTracking()
            .Where(l => l.Code == language)
            .Select(l => l.IsRtl)
            .FirstOrDefaultAsync(ct);

        return new Localizer(language, defaultLanguage, isRtl, requested, fallback);
    }

    public string T(string ns, string entityKey, string field, string? canonical)
    {
        var key = Key(ns, entityKey, field);
        if (_requested.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)) return value;
        if (_fallback.TryGetValue(key, out var fb) && !string.IsNullOrWhiteSpace(fb)) return fb;
        return canonical ?? string.Empty;
    }

    private static string Key(string ns, string entityKey, string field) => $"{ns}|{entityKey}|{field}";
}

public sealed class LanguageCatalog
{
    private readonly AppDbContext _db;
    public LanguageCatalog(AppDbContext db) => _db = db;

    public Task<List<Language>> ActiveAsync(CancellationToken ct = default) =>
        _db.Languages.AsNoTracking().Where(l => l.IsActive).OrderBy(l => l.SortOrder).ToListAsync(ct);

    public async Task<(string Language, bool IsRtl)> ResolveAsync(string? lang, string? acceptLanguage, CancellationToken ct = default)
    {
        var active = await ActiveAsync(ct);
        if (active.Count == 0) return ("en", false);

        var byCode = active.ToDictionary(l => l.Code, StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(lang) && byCode.TryGetValue(lang.Trim(), out var exact))
            return (exact.Code, exact.IsRtl);

        if (!string.IsNullOrWhiteSpace(acceptLanguage))
        {
            foreach (var part in acceptLanguage.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var code = part.Split(';')[0].Trim();
                var shortCode = code.Split('-')[0];
                if (byCode.TryGetValue(code, out var match) || byCode.TryGetValue(shortCode, out match))
                    return (match.Code, match.IsRtl);
            }
        }

        var fallback = active.FirstOrDefault(l => l.IsDefault) ?? active[0];
        return (fallback.Code, fallback.IsRtl);
    }

    public async Task<string> DefaultCodeAsync(CancellationToken ct = default)
    {
        var langs = await ActiveAsync(ct);
        return (langs.FirstOrDefault(l => l.IsDefault) ?? langs.FirstOrDefault())?.Code ?? "en";
    }
}
