using System.Text;

namespace Enhance.Api.Infrastructure.Sms;

/// <summary>
/// One place a phone number is written the way a gateway needs it: international, with the country code and nothing
/// in between.
///
/// The application accepts a number the way a person writes it, with spaces, dashes or brackets, and stores the
/// international form, because that is the only form a gateway can dial. A number without a country code cannot be
/// sent to at all, so it is refused at the door rather than stored and quietly never used.
/// </summary>
public static class PhoneNumbers
{
    /// <summary>
    /// The international form of a number, or null when the value cannot be one. "00" at the front is how half the
    /// world writes a country code, so it is read as "+" rather than rejected.
    /// </summary>
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var text = value.Trim();
        if (text.StartsWith("00", StringComparison.Ordinal)) text = "+" + text[2..];
        if (!text.StartsWith('+')) return null;

        var digits = new StringBuilder(text.Length);
        foreach (var c in text[1..])
        {
            if (char.IsDigit(c)) digits.Append(c);
            else if (c is ' ' or '-' or '(' or ')' or '.') continue;
            else return null;
        }

        var number = digits.ToString();
        if (number.Length < 8 || number.Length > 15) return null;
        if (number[0] == '0') return null;
        return "+" + number;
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
}
