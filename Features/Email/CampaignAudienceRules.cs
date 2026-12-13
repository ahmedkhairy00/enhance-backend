namespace Enhance.Api.Features.Email;

/// <summary>
/// Who may mail whom. A campaign speaks for the company to its own customers, which an admin and a manager decide;
/// a broker writes to his own book and his own VIPs and to nobody else's. That rule is written here once, so the
/// composer's selector, the write that queues a campaign and the send that resolves the list cannot disagree.
///
/// The set a broker is limited to is the same set every other team-scoped screen shows him: the enquiries he owns and
/// the ones an admin marked VIP inside them. Nothing here widens what he can already see.
/// </summary>
public static class CampaignAudienceRules
{
    /// <summary>The audiences a broker may use. Everything else stays with the admin and the manager.</summary>
    public static readonly IReadOnlyList<Domain.AudienceKind> BrokerAudiences =
        new[] { Domain.AudienceKind.Leads, Domain.AudienceKind.Vip };

    /// <summary>
    /// True when this caller composes for the whole workspace. Admin and Manager are the two roles the product has
    /// always let send to everyone; PlatformOwner is the operator and is treated as an admin in his own workspace.
    /// </summary>
    public static bool ComposesForTheWorkspace(IEnumerable<string> roles)
    {
        var held = roles.ToList();
        return held.Any(role => string.Equals(role, "Admin", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(role, "Manager", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(role, "PlatformOwner", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// True when this caller composes at all: the two console roles, the operator, and the broker. An Editor writes
    /// the site and a Customer buys from it; neither speaks for the company in an email.
    /// </summary>
    public static bool MayCompose(IEnumerable<string> roles) =>
        ComposesForTheWorkspace(roles)
        || roles.Any(role => string.Equals(role, "Sales", StringComparison.OrdinalIgnoreCase));

    /// <summary>True when this caller may address that audience.</summary>
    public static bool MayUse(IEnumerable<string> roles, Domain.AudienceKind audience) =>
        ComposesForTheWorkspace(roles) || BrokerAudiences.Contains(audience);

    /// <summary>The audiences to offer this caller, in the order the composer shows them.</summary>
    public static IReadOnlyList<string> AllowedFor(IEnumerable<string> roles) =>
        ComposesForTheWorkspace(roles)
            ? new[] { "users", "leads", "everyone", "role", "vip", "custom" }
            : new[] { "leads", "vip" };
}
