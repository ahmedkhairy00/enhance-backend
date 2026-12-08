namespace Enhance.Api.Features.Permissions;

public sealed record ComponentEntry(string Key, string Label, string Group, string Description);

/// <summary>
/// Every frontend component an admin is allowed to switch off. A component asks for its key through
/// the permission endpoint; adding a new one is a line here plus the key on the component.
/// </summary>
public static class ComponentRegistry
{
    public static readonly IReadOnlyList<ComponentEntry> All = new List<ComponentEntry>
    {
        new("site.header", "Header and navigation", "Public site", "Logo, menu and language switch."),
        new("site.hero", "Hero", "Public site", "First screen with the headline and the three promises."),
        new("site.featured", "Featured properties", "Public site", "Property cards on the home page."),
        new("site.projects", "Landmark projects", "Public site", "Project cards on the home page."),
        new("site.offering", "What we offer", "Public site", "The product section on the home page."),
        new("site.stats", "Catalogue numbers", "Public site", "The counters band."),
        new("site.testimonials", "Testimonials", "Public site", "Client quotes."),
        new("site.cta", "Call to action", "Public site", "The closing band that asks for a brief."),
        new("site.lead_form", "Enquiry form", "Public site", "The form that creates a lead."),
        new("site.whatsapp", "WhatsApp button", "Public site", "Floating WhatsApp contact button."),
        new("admin.overview", "Admin overview", "Admin", "Counters on the dashboard."),
        new("admin.reports", "Reports", "Admin", "Best and worst selling, top users and the sales leaderboard."),
        new("admin.properties", "Properties", "Admin", "The property list and editor."),
        new("admin.media", "Media library", "Admin", "Uploads and the media list."),
        new("admin.campaigns", "Email campaigns", "Admin", "Campaign builder and sending."),
        new("admin.users", "Users and roles", "Admin", "Team members and their roles."),
        new("admin.permissions", "Component permissions", "Admin", "This screen."),
        new("admin.billing", "Plan and subscription", "Admin", "Current plan, limits and upgrades.")
    };

    public static bool Exists(string key) => All.Any(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase));
}
