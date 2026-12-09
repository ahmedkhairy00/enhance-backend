using Enhance.Api.Domain;

namespace Enhance.Api.Domain.Validation;

/// <summary>
/// The one place a validation rule is written. The API enforces these, and the same set is published at
/// /api/meta/validation so the frontend validates with identical patterns and limits instead of its own copy.
/// </summary>
public static class RuleSet
{
    // Email: something@domain.tld, no spaces, no double dots at the domain start.
    public const string EmailPattern = @"^[A-Za-z0-9!#$%&'*+/=?^_`{|}~-]+(\.[A-Za-z0-9!#$%&'*+/=?^_`{|}~-]+)*@[A-Za-z0-9]([A-Za-z0-9-]*[A-Za-z0-9])?(\.[A-Za-z0-9]([A-Za-z0-9-]*[A-Za-z0-9])?)+$";

    // Phone: optional +, then 8 to 15 digits, with spaces, dashes or brackets allowed between them.
    public const string PhonePattern = @"^\+?[0-9](?:[0-9\s\-()]{6,18})[0-9]$";

    // Slug used in tenant and project URLs.
    public const string SlugPattern = @"^[a-z0-9]+(-[a-z0-9]+)*$";

    public const int NameMin = 2;
    public const int NameMax = 120;
    public const int EmailMax = 254;
    public const int MessageMax = 4000;
    public const int PasswordMin = 8;
    public const int PasswordMax = 128;
    public const int PageSizeMax = 100;

    public const decimal BudgetMin = 100_000m;
    public const decimal BudgetMax = 500_000_000m;

    public static readonly string[] Languages = ["en", "ar", "es", "de", "fr"];
    public static readonly string[] Roles = ["Admin", "Manager", "Sales", "Editor", "Customer"];

    /// <summary>
    /// Roles in the one order the application means them in: Admin, Manager, Sales, Editor, Customer, then any
    /// role outside that list. A person can hold several, and every payload that lists them uses this order, so
    /// the first entry is always the one that decides their permissions and no reader has to guess.
    /// </summary>
    public static IReadOnlyList<string> Ordered(IEnumerable<string> roles) =>
        roles
            .Where(role => !string.IsNullOrWhiteSpace(role))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(role => Array.FindIndex(Roles, known => string.Equals(known, role, StringComparison.OrdinalIgnoreCase)) is var index && index >= 0 ? index : int.MaxValue)
            .ThenBy(role => role, StringComparer.OrdinalIgnoreCase)
            .ToList();
    // Derived from the domain enums, never retyped, so the API's accepted values cannot drift from what it stores.
    public static readonly string[] LeadStatuses = CamelCaseNames<LeadStatus>();
    public static readonly string[] CampaignAudiences = CamelCaseNames<AudienceKind>();

    /// <summary>Published to the frontend so both sides validate with the same rules.</summary>
    private static string[] CamelCaseNames<T>() where T : struct, Enum =>
        Enum.GetNames<T>().Select(n => char.ToLowerInvariant(n[0]) + n[1..]).ToArray();

    public static object Describe() => new
    {
        patterns = new { email = EmailPattern, phone = PhonePattern, slug = SlugPattern },
        lengths = new
        {
            name = new { min = NameMin, max = NameMax },
            email = new { max = EmailMax },
            message = new { max = MessageMax },
            password = new { min = PasswordMin, max = PasswordMax }
        },
        ranges = new { budget = new { min = BudgetMin, max = BudgetMax }, pageSize = new { max = PageSizeMax } },
        allowed = new
        {
            languages = Languages, roles = Roles, audiences = CampaignAudiences, leadStatuses = LeadStatuses,
            roleLabels = RoleLabels.All()
        }
    };
}
