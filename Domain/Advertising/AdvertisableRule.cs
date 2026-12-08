namespace Enhance.Api.Domain.Advertising;

/// <summary>
/// A project may only be advertised when the approval it depends on is on file. The New Cities Authority
/// bans advertising a project's units before the ministerial decree approving the project or its
/// subdivision has been issued, and since 15 July 2026 the Supreme Council for Media Regulation requires
/// outlets to verify an approval from the Authority or the competent city agency before publishing
/// property advertising. The rule lives in one place so every screen and every future ad integration
/// asks the same question.
/// </summary>
public static class AdvertisableRule
{
    public static (bool IsAdvertisable, string? Reason) Evaluate(string? approvalReference, string? approvalAuthority)
    {
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(approvalReference)) missing.Add("approval reference");
        if (string.IsNullOrWhiteSpace(approvalAuthority)) missing.Add("approval authority");
        if (missing.Count == 0) return (true, null);

        var reason = missing.Count == 2
            ? "No approval reference and no approval authority on file."
            : $"No {missing[0]} on file.";
        return (false, reason);
    }
}
