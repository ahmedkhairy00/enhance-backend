using Enhance.Api.Common;
using Enhance.Api.Domain.Validation;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>Rules the API leans on everywhere, tested without a server.</summary>
public sealed class UnitRulesTests
{
    [Fact]
    public void Roles_are_ordered_so_the_first_is_the_one_that_wins()
    {
        var ordered = RuleSet.Ordered(["Editor", "Customer", "Admin", "Manager", "Sales"]);
        Assert.Equal(["Admin", "Manager", "Sales", "Editor", "Customer"], ordered);
        Assert.Equal("Admin", RuleSet.Ordered(["Admin", "Admin", "Sales"])[0]);
        Assert.Equal("Editor", RuleSet.Ordered(["Editor"])[0]);
        Assert.Empty(RuleSet.Ordered([]));
    }

    [Theory]
    [InlineData(0, 0, 1, 12, 0)]
    [InlineData(-5, -5, 1, 12, 0)]
    [InlineData(3, 25, 3, 25, 50)]
    [InlineData(2, 100_000, 2, 100, 100)]
    public void Paging_clamps_what_a_caller_can_ask_for(int page, int size, int expectedPage, int expectedSize, int expectedSkip)
    {
        var (p, s, skip) = Paging.Normalize(page, size);
        Assert.Equal(expectedPage, p);
        Assert.Equal(expectedSize, s);
        Assert.Equal(expectedSkip, skip);
    }

    [Theory]
    [InlineData("Villa in New Cairo", "villa-in-new-cairo")]
    [InlineData("  Shéïkh Zayed  ", "sheikh-zayed")]
    [InlineData("", "item")]
    [InlineData("!!!", "item")]
    public void Slugs_are_ascii_lower_and_never_empty(string input, string expected) =>
        Assert.Equal(expected, Slugger.Create(input));

    [Theory]
    [InlineData("not-an-email", true)]
    [InlineData("a@b.co", false)]
    [InlineData("", true)]
    public void Email_validation_refuses_what_is_not_an_address(string value, bool expectedError)
    {
        var errors = new FieldErrors().Email("email", value);
        Assert.Equal(expectedError, errors.Any);
    }

    [Fact]
    public void A_phone_number_that_is_not_a_number_is_refused()
    {
        Assert.True(new FieldErrors().Phone("phone", "call me").Any);
        Assert.False(new FieldErrors().Phone("phone", "+201124861015").Any);
        Assert.False(new FieldErrors().Phone("phone", null).Any);
    }
}
