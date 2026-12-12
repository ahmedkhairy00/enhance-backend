using Enhance.Api.Infrastructure.Leads;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// What a person reads where the email says why the enquiry is his. The stored reason names the rule; the reader gets a
/// sentence about himself, and a rule that no longer runs - the admin fallback - is never shown to him.
/// </summary>
public sealed class RoutingReasonTextTests
{
    [Theory]
    [InlineData("Least loaded across the workspace (1 open)", "You have the fewest open enquiries in the workspace.")]
    [InlineData("First in the rotation across the workspace", "You have the fewest open enquiries in the workspace.")]
    [InlineData("Least loaded across the workspace, no broker free", "No broker was free, so as the manager on duty it came to you.")]
    [InlineData("Owner of the project", "You run the development this enquiry is about.")]
    [InlineData("Advisor on the property", "You are the advisor on this property.")]
    [InlineData("Manager of the team that owns the unit", "You manage the team that works this development.")]
    [InlineData("No salesperson is available, so it goes to the admin", "Nobody else was free to take it, so it came to you.")]
    public void A_reason_reads_as_a_sentence_about_the_person(string stored, string shown) =>
        Assert.Equal(shown, LeadRoutingService.For(stored));

    [Fact]
    public void The_old_admin_rule_is_never_printed_as_itself()
    {
        var shown = LeadRoutingService.For("No team owns it, so it goes to the admin");
        Assert.DoesNotContain("admin", shown, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("team owns", shown, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void An_unknown_reason_says_something_true_and_nothing_internal() =>
        Assert.Equal("It came to you from the workspace rotation.", LeadRoutingService.For("some future rule"));
}
