namespace Enhance.Api.Infrastructure.Configuration;

/// <summary>
/// Reads a setting, and when it is absent, the flattened spelling of the same name.
///
/// The hosting panel has been seen writing Tenancy__DefaultSlug as Tenancy_DefaultSlug and Cors__AllowedOrigins__0 as
/// Cors_AllowedOrigins_0. To the configuration system those are different keys, so the setting is dropped without a
/// word, the application quietly falls back to its built-in default, and the operator sees a value in the panel that
/// the application has never read. That cost an afternoon once. Reading the flattened spelling as a fallback makes the
/// application agree with what the panel shows.
/// </summary>
public static class Settings
{
    public static string? Read(IConfiguration config, string key)
    {
        var value = config[key];
        if (!string.IsNullOrWhiteSpace(value)) return value;
        var flattened = config[key.Replace(":", "_")];
        return string.IsNullOrWhiteSpace(flattened) ? null : flattened;
    }

    /// <summary>
    /// The flattened spelling wins when it is present. A flattened name can only come from an App Setting: the JSON
    /// files cannot produce one, because their keys use colons. So when the panel holds one, that is the operator's
    /// explicit instruction and it beats a value shipped in appsettings.
    /// </summary>
    public static string? ReadOverride(IConfiguration config, string key)
    {
        var flattened = config[key.Replace(":", "_")];
        if (!string.IsNullOrWhiteSpace(flattened)) return flattened;
        var value = config[key];
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    public static int? ReadOverrideInt(IConfiguration config, string key)
    {
        var raw = ReadOverride(config, key);
        return int.TryParse(raw, out var parsed) ? parsed : null;
    }

    public static bool? ReadOverrideBool(IConfiguration config, string key)
    {
        var raw = ReadOverride(config, key);
        return bool.TryParse(raw, out var parsed) ? parsed : null;
    }

    public static int? ReadInt(IConfiguration config, string key)
    {
        var raw = Read(config, key);
        return int.TryParse(raw, out var parsed) ? parsed : null;
    }

    public static bool? ReadBool(IConfiguration config, string key)
    {
        var raw = Read(config, key);
        return bool.TryParse(raw, out var parsed) ? parsed : null;
    }
}
