using System.Text;

namespace Enhance.Api.Infrastructure.Sms;

/// <summary>Why a number could not be written in the one form the application stores.</summary>
public enum PhoneProblem
{
    /// <summary>It could, and <see cref="PhoneParse.Number"/> holds it.</summary>
    None,

    /// <summary>Nothing was given. The caller decides whether empty means "no number" or "a missing field".</summary>
    Missing,

    /// <summary>No plus and no country: the country is not in the value, and it is never read out of the digits.</summary>
    NoCountryCode,

    /// <summary>Letters or symbols a number cannot contain.</summary>
    NotANumber,

    /// <summary>Not 8 to 15 digits in all, which is every number E.164 allows.</summary>
    WrongLength,

    /// <summary>The country is known and its plan gives the number a different length.</summary>
    WrongLengthForCountry,

    /// <summary>A country was named and the number carries another one.</summary>
    NotThatCountry,

    /// <summary>A country was named that this application has no plan for.</summary>
    UnknownCountry
}

/// <summary>
/// What a typed number came to: the one form the application stores, or the rule it broke. <c>Country</c> is the
/// country the number belongs to when that is known, and <c>NationalDigits</c> is how many digits follow its calling
/// code, which is the number the refusal is about.
/// </summary>
public readonly record struct PhoneParse(string? Number, PhoneProblem Problem, PhoneCountry? Country, int NationalDigits,
    string? TypedCountry = null)
{
    public bool Ok => Problem == PhoneProblem.None && Number is not null;

    /// <summary>
    /// The stable name of the rule that was broken, for a screen that writes its own sentence. These names are part of
    /// the API: a screen matches on them, so they do not change with the wording of the message.
    /// </summary>
    public string Code => Problem switch
    {
        PhoneProblem.NoCountryCode => "no_country_code",
        PhoneProblem.NotANumber => "not_a_number",
        PhoneProblem.WrongLength => "bad_length",
        PhoneProblem.WrongLengthForCountry => "wrong_length",
        PhoneProblem.NotThatCountry => "wrong_country",
        PhoneProblem.UnknownCountry => "unknown_country",
        _ => "invalid_phone"
    };

    /// <summary>
    /// The values the sentence needs: a country as its two letter code and its dialling code, a length as the numbers
    /// a country's plan allows and the length that arrived. Never a country's name, because the screen already has a
    /// name for every country in the language it is written in and should use that one.
    /// </summary>
    public IReadOnlyDictionary<string, object?> Params => Problem switch
    {
        PhoneProblem.WrongLength => new Dictionary<string, object?> { ["min"] = 8, ["max"] = 15 },
        PhoneProblem.WrongLengthForCountry => new Dictionary<string, object?>
        {
            ["country"] = Country!.Code,
            ["dialCode"] = "+" + Country.CallingCode,
            ["expected"] = Country.NationalLengths,
            ["actual"] = NationalDigits
        },
        PhoneProblem.NotThatCountry => new Dictionary<string, object?>
        {
            ["country"] = Country!.Code,
            ["dialCode"] = "+" + Country.CallingCode
        },
        PhoneProblem.UnknownCountry => new Dictionary<string, object?> { ["country"] = TypedCountry },
        _ => new Dictionary<string, object?>()
    };

    /// <summary>
    /// The refusal, in words a person can act on: what was wrong with the value, and what a right one looks like.
    /// It names the country and both lengths when the length is the thing that is wrong, because "invalid number" on a
    /// number a person knows is correct is the message that makes them give up.
    /// </summary>
    public string Message(string field = "phone") => Problem switch
    {
        PhoneProblem.NoCountryCode =>
            $"{field} must include its country code, for example +20 100 000 0000. Without one there is nowhere to send a code.",
        PhoneProblem.NotANumber =>
            $"{field} is not a phone number.",
        PhoneProblem.WrongLength =>
            $"{field} must be a country code followed by 8 to 15 digits, for example +20 100 000 0000.",
        PhoneProblem.WrongLengthForCountry =>
            $"{field} is not a valid number for {Country!.Name}: after +{Country.CallingCode} a number there has " +
            $"{Country.Lengths} digits, and this one has {NationalDigits}.",
        PhoneProblem.NotThatCountry =>
            $"{field} is not a number for {Country!.Name}: numbers there start with +{Country.CallingCode}.",
        PhoneProblem.UnknownCountry =>
            "country must be a two letter country code this application knows, for example EG.",
        _ => $"{field} is not a valid phone number."
    };
}

/// <summary>
/// One place a phone number is written the way a gateway needs it: international, with the country code and nothing
/// in between.
///
/// The application accepts a number the way a person writes it, with spaces, dashes or brackets, and stores the
/// international form, because that is the only form a gateway can dial. A number without a country code cannot be
/// sent to at all, so it is refused at the door rather than stored and quietly never used: the password reset sends
/// its code to this number, and a number the gateway cannot dial is an account that cannot get back in.
///
/// The country is never guessed from the digits. A number that carries its own country code is read from that code;
/// a number written in local form is only accepted when the caller says which country it is in, and then the country's
/// own length rule decides whether it is really that country's number.
/// </summary>
public static class PhoneNumbers
{
    /// <summary>
    /// The international form of a number, or null when the value cannot be one. "00" at the front is how half the
    /// world writes a country code, so it is read as "+" rather than rejected.
    /// </summary>
    public static string? Normalize(string? value) => Parse(value).Number;

    /// <summary>
    /// Read a number the way a person wrote it and return the form to store, or the rule it broke.
    /// <paramref name="country"/> is the country the caller says the number is in, as a two letter code: it is
    /// optional, and it is what makes a local number ("0100 000 0000") storable at all.
    /// </summary>
    public static PhoneParse Parse(string? value, string? country = null)
    {
        PhoneCountry? named = null;
        if (!string.IsNullOrWhiteSpace(country))
        {
            named = PhoneCountries.Of(country);
            if (named is null)
                return new PhoneParse(null, PhoneProblem.UnknownCountry, null, 0, country.Trim().ToUpperInvariant());
        }

        if (string.IsNullOrWhiteSpace(value)) return new PhoneParse(null, PhoneProblem.Missing, named, 0);

        var text = value.Trim();
        var international = text.StartsWith('+') || text.StartsWith("00", StringComparison.Ordinal);
        if (text.StartsWith("00", StringComparison.Ordinal)) text = "+" + text[2..];

        // What cannot be a number at all is answered first, so a person who typed words is told that, not that their
        // country code is missing.
        if (!Digits(international ? text[1..] : text, out var digits))
            return new PhoneParse(null, PhoneProblem.NotANumber, named, 0);

        // A local number with no country named is the one thing this refuses to do anything clever with: picking a
        // country for it is how a Cairo number becomes a Gulf one.
        if (!international && named is null) return new PhoneParse(null, PhoneProblem.NoCountryCode, null, 0);

        if (!international)
        {
            // The country was named, so the local form is readable rather than a guess: the trunk zero every national
            // plan puts in front of a number is dropped, and the country's own code goes where it belongs.
            digits = digits.TrimStart('0');
            if (digits.Length == 0) return new PhoneParse(null, PhoneProblem.NotANumber, named, 0);
            digits = named!.CallingCode + digits;
        }
        else if (named is not null && !digits.StartsWith(named.CallingCode, StringComparison.Ordinal))
        {
            // The number says it is somewhere else than the caller does. One of the two is wrong, and a stored number
            // that belongs to neither country is the one outcome worth refusing outright.
            return new PhoneParse(null, PhoneProblem.NotThatCountry, named, digits.Length);
        }

        if (digits.Length < 8 || digits.Length > 15)
            return new PhoneParse(null, PhoneProblem.WrongLength, named, digits.Length);

        // No national number starts with a zero once the country code is off the front of it.
        if (digits[0] == '0') return new PhoneParse(null, PhoneProblem.NotANumber, named, digits.Length);

        var known = named ?? PhoneCountries.Carried(digits);
        if (known is null) return new PhoneParse("+" + digits, PhoneProblem.None, null, digits.Length);

        var national = digits.Length - known.CallingCode.Length;
        if (!known.NationalLengths.Contains(national))
            return new PhoneParse(null, PhoneProblem.WrongLengthForCountry, known, national);

        return new PhoneParse("+" + digits, PhoneProblem.None, known, national);
    }

    /// <summary>
    /// The number as a screen may show it: the country code and the last three digits, and dots for the rest. Enough
    /// for a person to recognise their own number, not enough to be worth reading out of a screenshot.
    /// </summary>
    public static string? Mask(string? value)
    {
        var normalized = Normalize(value);
        if (normalized is null) return null;
        var digits = normalized[1..];
        var head = digits.Length >= 4 ? digits[..2] : digits;
        var tail = digits.Length >= 4 ? digits[^3..] : string.Empty;
        return $"+{head}{new string('•', Math.Max(0, digits.Length - head.Length - tail.Length))}{tail}";
    }

    /// <summary>
    /// The digits of a number written with the spacing people use, or false when it holds anything a number cannot:
    /// a letter, or a plus in the middle of it.
    /// </summary>
    private static bool Digits(string text, out string digits)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (char.IsDigit(c)) builder.Append(c);
            else if (c is ' ' or '-' or '(' or ')' or '.' or '/' or '\u00A0' or '\u2011' or '\u2013' or '\u2014') continue;
            else
            {
                digits = string.Empty;
                return false;
            }
        }

        digits = builder.ToString();
        return true;
    }
}
