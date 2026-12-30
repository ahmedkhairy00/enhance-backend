namespace Enhance.Api.Features.Permissions;

/// <summary>
/// One switch. <c>DefaultRoles</c> narrows a component that is not the whole workspace's furniture: when it is set,
/// the component is on for those roles and off for everyone else until a row says otherwise. Null means the module's
/// own default, which is what almost every component wants.
/// </summary>
public sealed record ComponentEntry(string Key, string Label, string Group, string ModuleKey, string Description,
    IReadOnlyList<string>? DefaultRoles = null);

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
    /// <summary>The module whose components belong to the operator's console rather than to one workspace.</summary>
    public const string PlatformModule = "platform";

    /// <summary>The screen that decides every other switch, and the one that cannot be switched off for Admin.</summary>
    public const string AdminPermissions = "admin.permissions";

    /// <summary>
    /// Creating, editing and removing listings: the units, the projects and the developer records behind them. The
    /// Admin holds it without a row saying so; a Manager gets it when an admin grants it, which is how a workspace
    /// hands over the catalogue without handing over the workspace. It is one switch because it is one question, and
    /// a grant cannot widen a route whose policy refuses the caller.
    /// </summary>
    /// <summary>
    /// A person's own numbers, as opposed to the team's: their listings, their enquiries and their row. Separate from
    /// the team report because the two are different amounts of trust - a broker reads their own book, a Manager reads
    /// the workspace - and one switch covering both would have to answer for whichever is wider.
    /// </summary>
    public const string AdminReportsMine = "admin.reports.mine";

    /// <summary>
    /// Teams: the record of who works in which team and who manages it. Its own switch because it is the admin's
    /// structure, not a screen a broker or a manager reads.
    /// </summary>
    public const string AdminTeams = "admin.teams";

    public const string AdminListings = "admin.listings";

    /// <summary>
    /// Reading the catalogue: the unit list and one unit's own record, without the ability to change either.
    ///
    /// It is separate from <see cref="AdminListings"/> because they are two different amounts of trust, and because a
    /// salesperson cannot sell what they cannot see: without this, the New contract screen has nothing to offer a unit
    /// picker and refuses at the guard instead - a dead end dressed as a safety measure. Reading is not writing: every
    /// edit route stays on admin.listings.
    /// </summary>
    public const string AdminListingsRead = "admin.listings.read";

    /// <summary>
    /// Creating an account. It is a privilege rather than a role, on purpose: an admin hands it to a manager who is
    /// hiring, and takes it back the same way. Creating is separate from reading the people list, because reading who
    /// works here and deciding who may join are two different amounts of trust.
    /// </summary>
    public const string AdminAccountsCreate = "admin.accounts.create";

    /// <summary>
    /// Adding a development. The second of the two abilities an admin hands a manager while the owner is away, and it
    /// is separate from the catalogue: adding a project is not editing somebody else's units.
    /// </summary>
    public const string AdminProjectsCreate = "admin.projects.create";

    /// <summary>
    /// The workspace's own words on its own site: the page sections, the hero, the navigation and the translations
    /// behind them. Editing the site is the manager's job, not a broker's, so it is on for the two console roles and
    /// off for a Sales login until an admin grants it. The public site itself is not governed by this switch: a
    /// visitor reads the site whatever a staff account may edit.
    /// </summary>
    public const string AdminContent = "admin.content";

    /// <summary>Contracts: the record, the workspace's own wording and the paper that comes out of it.</summary>
    /// <summary>
    /// Composing and sending a campaign, and the audience list the composer reads to choose one. A broker holds it
    /// too, and his audience is his own book and his own VIPs.
    /// </summary>
    public const string AdminCampaigns = "admin.campaigns";
    public const string AdminContracts = "admin.contracts";
    /// <summary>The enquiry board: the enquiries themselves and the routing board work is handed out from.</summary>
    public const string AdminLeads = "admin.leads";

    /// <summary>
    /// The scheduled report emails: the sales, KPI and project numbers that arrive on the 1st and the 16th and at
    /// every fiscal boundary. It is its own switch because it decides who an email reaches, not which screen opens:
    /// an admin turning it off for a person or a role stops the report for exactly them.
    /// </summary>
    public const string AdminReportsScheduled = "admin.reports.scheduled";

    /// <summary>
    /// Everyone's appointments: the team calendar. A broker's own book is theirs by right; reading every colleague's
    /// diary is a privilege the workspace hands over, so it is off for a broker until somebody grants it and can be
    /// taken back the same way. It is one switch because it is one question: whose appointments may this person see.
    /// </summary>
    public const string AdminAppointmentsAll = "admin.appointments.all";

    /// <summary>The roles that hold the team calendar without a row saying so: the two that run the desk.</summary>
    /// <summary>The roles a back-office policy names: the console's own two.</summary>
    public static readonly IReadOnlyList<string> ManagerRoles = ["Admin", "Manager"];

    /// <summary>The roles the Staff policy names: everyone who works in the console, brokers and editors included.</summary>
    public static readonly IReadOnlyList<string> StaffRoles = ["Admin", "Manager", "Sales", "Editor"];

    /// <summary>The roles that work a deal: a contract carries both parties' identifiers, addresses and the money.</summary>
    public static readonly IReadOnlyList<string> AdvisorRoles = ["Admin", "Manager", "Sales"];

    public static readonly IReadOnlyList<string> AppointmentAdvisorRoles = ManagerRoles;

    public const string PlatformWorkspaces = "platform.workspaces";
    public const string PlatformCreate = "platform.create";
    public const string PlatformDeactivate = "platform.deactivate";

    /// <summary>
    /// Removing a workspace from the platform. Its own switch, not part of the list: reading the platform and taking a
    /// company off it are different amounts of trust, so a person who may only look is refused this.
    /// </summary>
    public const string PlatformDelete = "platform.delete";

    /// <summary>
    /// The slides on the platform's own front page. The page is public, so this switch does not decide who reads it:
    /// it decides who may change the pictures, the words and the one way in on each slide. On for the operator, off
    /// for a workspace admin until it is granted, like the rest of the console.
    /// </summary>
    public const string PlatformHero = "platform.hero";

    /// <summary>The platform's own page: every block on it, its words in every language, and the items inside it.</summary>
    public const string PlatformContent = "platform.content";

    /// <summary>The pictures and videos the platform's own page can use.</summary>
    public const string PlatformMedia = "platform.media";

    /// <summary>
    /// Recording that a company's broker licence was checked, and withdrawing that when it no longer holds. Every
    /// workspace starts unlicensed, and an owner will only appoint a company the platform has verified, so without
    /// this switch the appointment rule refuses everybody.
    /// </summary>
    public const string PlatformLicence = "platform.licence";

    /// <summary>The only role that holds the console components without a row saying so.</summary>
    public const string OperatorRole = "PlatformOwner";

    public static readonly IReadOnlyList<ModuleEntry> Modules = new List<ModuleEntry>
    {
        new("public-site", "Public site"),
        new("admin", "Admin"),
        new(PlatformModule, "Platform")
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
        new("admin.overview", "Admin overview", "Admin", "admin", "Counters on the dashboard.", StaffRoles),
        new("admin.reports", "Reports", "Admin", "admin", "Best and worst selling, top users and the sales leaderboard.", ManagerRoles),
        new(AdminReportsMine, "My reports", "Admin", "admin",
            "The signed-in person's own numbers: their listings, their enquiries and their own row on the board.",
            StaffRoles),
        new(AdminReportsScheduled, "Scheduled report emails", "Admin", "admin", "Who the sales, KPI and project report reaches by email on the 1st, the 16th and at each fiscal boundary.", ManagerRoles),
        new("admin.properties", "Properties", "Admin", "admin", "The property list and editor.", ManagerRoles),
        new(AdminContent, "Site text and pages", "Admin", "admin",
            "The workspace's own words on its site: page sections, the hero, the navigation and the translations behind them.",
            ManagerRoles),
        new("admin.media", "Media library", "Admin", "admin", "Uploads and the media list.", ManagerRoles),
        new(AdminCampaigns, "Email campaigns", "Admin", "admin",
            "Campaign builder and sending. A broker holds it too, and his audience is his own book and his own VIPs.",
            AdvisorRoles),
        new(AdminLeads, "Enquiries", "Admin", "admin",
            "The enquiry board and the routing board work is handed out from. A content role writes the site, not a customer's details.",
            AdvisorRoles),
        new(AdminContracts, "Contracts", "Admin", "admin", "Sale and rent contracts, the workspace's own contract wording, the print view and the PDF.", AdvisorRoles),
        new(AdminTeams, "Teams", "Admin", "admin",
            "The teams a workspace works in: who manages each one and who is on it. A person is on one team.", ManagerRoles),
        new("admin.users", "Users and roles", "Admin", "admin", "Team members and their roles.", ["Admin"]),
        new(AdminProjectsCreate, "Add projects", "Admin", "admin",
            "Adding a development to the catalogue. An admin grants it to a manager while the owner is away, and can take it back the same way.",
            ["Admin"]),
        new(AdminAccountsCreate, "Create accounts", "Admin", "admin",
            "Adding a person to the workspace. An admin grants it to a manager who is hiring; the role he may hand out is always below his own.",
            ["Admin"]),
        new(AdminListingsRead, "Read the unit catalogue", "Admin", "admin",
            "The unit list and a unit's own record, without the ability to change either. A salesperson holds it so they can put a unit into a contract.",
            AdvisorRoles),
        new(AdminListings, "Create and edit listings", "Admin", "admin",
            "Adding, editing and removing units and projects, and the developer records behind them. The Admin holds this always; a Manager holds it by default, because the catalogue is what he runs.",
            ManagerRoles),
        new(AdminPermissions, "Component permissions", "Admin", "admin", "This screen.", ["Admin"]),
        // There is deliberately no component for the plan and subscription screen. Its only route is the plan snapshot
        // the front reads for every staff role, so a switch over it could not change anything a workspace can see or
        // do, and a switch that changes nothing is worse than no switch. Adding one back means giving it a route it
        // actually guards.
        new(AdminAppointmentsAll, "Everyone's appointments", "Admin", "admin",
            "The whole team's calendar: every broker's appointments in one view, and opening another person's day.",
            AppointmentAdvisorRoles),
        new(PlatformWorkspaces, "Workspace list", "Platform", PlatformModule, "Every workspace on the platform, what is inside each one, and the totals across all of them."),
        new(PlatformCreate, "Create a workspace", "Platform", PlatformModule, "Start a workspace on a free trial and hand it to its owner."),
        new(PlatformDeactivate, "Switch a workspace off", "Platform", PlatformModule, "Take a workspace offline, or bring it back, without deleting anything."),
        new(PlatformDelete, "Delete a workspace", "Platform", PlatformModule, "Remove a workspace from the platform: its row and everything in it stay, its address stops working and its people cannot sign in. Reversible."),
        new(PlatformHero, "The front page slider", "Platform", PlatformModule, "The slides on the platform's own front page: the picture, the headline, the line under it and the one way in, in every language the page runs."),
        new(PlatformContent, "The front page", "Platform", PlatformModule, "Every block on the platform's own front page: its words in every language, the picture or video it carries, the order it renders in and whether it is on."),
        new(PlatformMedia, "Front page media", "Platform", PlatformModule, "The pictures and videos the platform's own front page can use."),
        new(PlatformLicence, "Verify a company's licence", "Platform", PlatformModule,
            "Record the licence number, the authority that issued it and the note saying what was checked, or withdraw a verification with a reason. An owner can only appoint a company that holds a verification."),
    };

    public static bool Exists(string key) => All.Any(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// What a component is worth when no row mentions it. Everything a workspace owns is on for everyone: the site
    /// and the back office are the workspace's own furniture. Two things are not: a component that names its own
    /// default roles is on for those alone, and the console components are on for the operator alone, because they
    /// reach past the workspace: a Manager does not see every company on the platform until someone hands them that
    /// component on purpose.
    /// </summary>
    public static bool DefaultVisible(string key, string moduleKey, IEnumerable<string> roles)
    {
        var held = roles.ToList();
        if (Entry(key)?.DefaultRoles is { Count: > 0 } allowed)
            return held.Any(role => allowed.Contains(role, StringComparer.OrdinalIgnoreCase));

        return !string.Equals(moduleKey, PlatformModule, StringComparison.OrdinalIgnoreCase)
            || held.Any(role => string.Equals(role, OperatorRole, StringComparison.OrdinalIgnoreCase));
    }

    public static ComponentEntry? Entry(string key) =>
        All.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>True when the key belongs to the console, which is what the write guard keys off.</summary>
    public static bool IsPlatform(string key) =>
        string.Equals(Entry(key)?.ModuleKey, PlatformModule, StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyList<ComponentEntry> InModule(string moduleKey) =>
        All.Where(c => string.Equals(c.ModuleKey, moduleKey, StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>The key as the registry spells it, so a row never lands with different casing than its neighbours.</summary>
    public static string Canonical(string key) =>
        All.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase))?.Key ?? key;

    public static ModuleEntry? Module(string key) =>
        Modules.FirstOrDefault(m => string.Equals(m.Key, key, StringComparison.OrdinalIgnoreCase));

    public static bool ModuleExists(string key) => Module(key) is not null;
}
