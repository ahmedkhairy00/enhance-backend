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

    public static bool? ReadBool(IConfiguration config, string key)
    {
        var raw = Read(config, key);
        return bool.TryParse(raw, out var parsed) ? parsed : null;
    }
}
