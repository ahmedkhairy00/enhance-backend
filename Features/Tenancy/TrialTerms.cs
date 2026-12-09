namespace Enhance.Api.Features.Tenancy;

/// <summary>
/// The trial as configured: which plan a new workspace starts on and how many days it runs. Signup, the workspace
/// factory and the public offer the landing page reads all take their numbers from here, so the length a page
/// promises and the length a workspace actually gets are the same read of the same configuration.
/// </summary>
public sealed record TrialTerms(string PlanCode, int Days)
{
    public const string FallbackPlanCode = "growth";
    public const int FallbackDays = 14;

    public static TrialTerms From(IConfiguration config) => new(
        config["Billing:TrialPlanCode"] is { Length: > 0 } code ? code.Trim() : FallbackPlanCode,
        config.GetValue("Billing:TrialDays", FallbackDays));
}
