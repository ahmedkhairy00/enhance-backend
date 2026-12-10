using Enhance.Api.Infrastructure.Sms;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// One stored shape for a phone number, and the country's own length rule behind it:
///
/// the same number written four ways becomes one value; a number with no country code is refused rather than given
/// one; a country picked by the person is honoured, and a number that contradicts it is refused; a number that is the
/// wrong length for its country is refused in words that say which country and both lengths, because a person who
/// knows their number is right will not guess what to change otherwise.
/// </summary>
public sealed class PhoneNumberTests
{
    [Theory]
    [InlineData("+201000000000", null, "+201000000000")]
    [InlineData("+20 100 000 0000", null, "+201000000000")]
    [InlineData("+20 (100) 000-0000", null, "+201000000000")]
    [InlineData("00201000000000", null, "+201000000000")]
    [InlineData("01000000000", "EG", "+201000000000")]
    [InlineData("0100 000 0000", "eg", "+201000000000")]
    [InlineData("0501234567", "SA", "+966501234567")]
    [InlineData("+971 50 123 4567", "AE", "+971501234567")]
    [InlineData("+14155550123", "US", "+14155550123")]
    public void An_accepted_number_is_stored_international(string typed, string? country, string expected)
    {
        var parsed = PhoneNumbers.Parse(typed, country);
        Assert.True(parsed.Ok, parsed.Message());
        Assert.Equal(expected, parsed.Number);
        // and what was stored reads back as itself, so a number saved once never has to be saved again
        Assert.Equal(PhoneProblem.None, PhoneNumbers.Parse(expected).Problem);
    }

    [Theory]
    [InlineData("01000000000", null, PhoneProblem.NoCountryCode)]
    [InlineData("01000000000", "EG", PhoneProblem.None)]
    [InlineData("+2010000000", "EG", PhoneProblem.WrongLengthForCountry)]
    [InlineData("+9715012345", "AE", PhoneProblem.WrongLengthForCountry)]
    [InlineData("+971501234567", "EG", PhoneProblem.NotThatCountry)]
    [InlineData("+971501234567", "SA", PhoneProblem.NotThatCountry)]
    [InlineData("call me", null, PhoneProblem.NotANumber)]
    [InlineData("+2010abc00000", null, PhoneProblem.NotANumber)]
    [InlineData("+1234567", null, PhoneProblem.WrongLength)]
    [InlineData("+1234567890123456", null, PhoneProblem.WrongLength)]
    [InlineData("+201000000000", "ZZ", PhoneProblem.UnknownCountry)]
    public void A_number_is_refused_by_the_rule_it_broke(string typed, string? country, PhoneProblem expected)
    {
        var parsed = PhoneNumbers.Parse(typed, country);
        Assert.Equal(expected, parsed.Problem);
        if (expected != PhoneProblem.None) Assert.Null(parsed.Number);
    }

    [Fact]
    public void The_country_is_never_read_out_of_the_digits()
    {
        // The same local digits are a valid Egyptian number and an invalid Saudi one. Neither is stored unless the
        // person says which country it is, because a guess is how a Cairo number becomes a Gulf one.
        Assert.Equal(PhoneProblem.NoCountryCode, PhoneNumbers.Parse("01000000000").Problem);
        Assert.Equal(PhoneProblem.WrongLengthForCountry, PhoneNumbers.Parse("01000000000", "SA").Problem);
        Assert.Equal("+201000000000", PhoneNumbers.Parse("01000000000", "EG").Number);
    }

    [Fact]
    public void A_wrong_length_says_which_country_and_both_lengths()
    {
        var message = PhoneNumbers.Parse("+2010000000", "EG").Message();
        Assert.Contains("Egypt", message);
        Assert.Contains("+20", message);
        Assert.Contains("10", message);
        Assert.Contains("9", message);
    }

    [Fact]
    public void A_number_with_no_country_is_told_what_to_write_instead()
    {
        var message = PhoneNumbers.Parse("01000000000").Message();
        Assert.Contains("country code", message);
        Assert.Contains("+20 100 000 0000", message);
    }

    [Fact]
    public void A_stored_number_reads_back_the_same_and_masks_the_middle()
    {
        // What the reset screen shows: the code the number went to, and the last three digits of it.
        Assert.Equal("+20•••••••000", PhoneNumbers.Mask("+201000000000"));
        Assert.Null(PhoneNumbers.Mask("01000000000"));
        Assert.Null(PhoneNumbers.Normalize(null));
        Assert.Null(PhoneNumbers.Normalize("  "));
    }
}
