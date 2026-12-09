namespace Enhance.Api.Features.Permissions;

public sealed record ComponentEntry(string Key, string Label, string Group, string ModuleKey, string Description);

public sealed record ModuleEntry(string Key, string Label);

/// <summary>
/// Every frontend component an admin is allowed to switch off. A component asks for its key through
/// the permission endpoint; adding a new one is a line here plus the key on the component.
///
/// Each entry carries a stable module key next to the display group. The group is a label the screen may
/// reword or translate; the module key is the identity the permission API switches a whole module by, so it
/// must never change once rows point at it.
/// </summary>
public static class ComponentRegistry
{
    public static readonly IReadOnlyList<ModuleEntry> Modules = new List<ModuleEntry>
    {
        new("public-site", "Public site"),
        new("admin", "Admin")
    };

    public static readonly IReadOnlyList<ComponentEntry> All = new List<ComponentEntry>
    {
        new("site.header", "Header and navigation", "Public site", "public-site", "Logo, menu and language switch."),
        new("site.hero", "Hero", "Public site", "public-site", "First screen with the headline and the three promises."),
        new("site.featured", "Featured properties", "Public site", "public-site", "Property cards on the home page."),
        new("site.projects", "Landmark projects", "Public site", "public-site", "Project cards on the home page."),
        new("site.offering", "What we offer", "Public site", "public-site", "The product section on the home page."),
        new("site.stats", "Catalogue numbers", "Public site", "public-site", "The counters band."),
        new("site.testimonials", "Testimonials", "Public site", "public-site", "Client quotes."),
        new("site.cta", "Call to action", "Public site", "public-site", "The closing band that asks for a brief."),
        new("site.lead_form", "Enquiry form", "Public site", "public-site", "The form that creates a lead."),
        new("site.whatsapp", "WhatsApp button", "Public site", "public-site", "Floating WhatsApp contact button."),
        new("admin.overview", "Admin overview", "Admin", "admin", "Counters on the dashboard."),
        new("admin.reports", "Reports", "Admin", "admin", "Best and worst selling, top users and the sales leaderboard."),
        new("admin.properties", "Properties", "Admin", "admin", "The property list and editor."),
        new("admin.media", "Media library", "Admin", "admin", "Uploads and the media list."),
        new("admin.campaigns", "Email campaigns", "Admin", "admin", "Campaign builder and sending."),
        new("admin.users", "Users and roles", "Admin", "admin", "Team members and their roles."),
        new("admin.permissions", "Component permissions", "Admin", "admin", "This screen."),
        new("admin.billing", "Plan and subscription", "Admin", "admin", "Current plan, limits and upgrades.")
    };

    public static bool Exists(string key) => All.Any(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>The key as the registry spells it, so a row never lands with different casing than its neighbours.</summary>
    public static string Canonical(string key) =>
        All.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase))?.Key ?? key;

    public static ModuleEntry? Module(string key) =>
        Modules.FirstOrDefault(m => string.Equals(m.Key, key, StringComparison.OrdinalIgnoreCase));

    public static bool ModuleExists(string key) => Module(key) is not null;
}
