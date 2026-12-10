namespace Enhance.Api.Infrastructure.Sms;

/// <summary>
/// A country as a phone number needs it: the code every number in it starts with, and how many digits follow that
/// code in that country's own plan.
///
/// The lengths are what the plan uses, not what a particular operator likes: where a country numbers its mobiles and
/// its landlines differently, both are listed, and where a plan varies a lot the whole range is listed. That way the
/// check refuses the number that really is the wrong length for its country, and never the one that is merely
/// unusual.
/// </summary>
public sealed record PhoneCountry(string Code, string Name, string CallingCode, int[] NationalLengths)
{
    /// <summary>The lengths in words, for the message that refuses a number: "10", "9 or 10", "9, 10 or 11".</summary>
    public string Lengths => NationalLengths.Length == 1
        ? NationalLengths[0].ToString()
        : string.Join(", ", NationalLengths[..^1]) + " or " + NationalLengths[^1];
}

/// <summary>
/// The countries this application writes numbers for. It is a table on purpose: a numbering plan is a fact about a
/// country that changes a few times a decade, and reading it here means the check works with no network, no data file
/// and nothing to keep in step with a package.
///
/// A country that is not in this table is not refused: a number whose country this table does not know is checked for
/// the shape every country shares (a plus, then 8 to 15 digits) and stored. A short table that refuses nothing outside
/// itself is better than a long one that turns away a real customer's number because a plan changed.
/// </summary>
public static class PhoneCountries
{
    public static readonly PhoneCountry[] All =
    [
        new("EG", "Egypt", "20", [9, 10]),
        new("SA", "Saudi Arabia", "966", [9]),
        new("AE", "United Arab Emirates", "971", [8, 9]),
        new("QA", "Qatar", "974", [8]),
        new("KW", "Kuwait", "965", [8]),
        new("BH", "Bahrain", "973", [8]),
        new("OM", "Oman", "968", [8]),
        new("JO", "Jordan", "962", [8, 9]),
        new("LB", "Lebanon", "961", [7, 8]),
        new("IQ", "Iraq", "964", [9, 10]),
        new("PS", "Palestine", "970", [9]),
        new("SY", "Syria", "963", [9]),
        new("YE", "Yemen", "967", [7, 8, 9]),
        new("MA", "Morocco", "212", [9]),
        new("DZ", "Algeria", "213", [8, 9]),
        new("TN", "Tunisia", "216", [8]),
        new("LY", "Libya", "218", [8, 9]),
        new("SD", "Sudan", "249", [9]),
        new("TR", "Turkey", "90", [10]),
        new("IL", "Israel", "972", [9]),
        new("CY", "Cyprus", "357", [8]),
        new("GB", "United Kingdom", "44", [9, 10]),
        new("IE", "Ireland", "353", [7, 8, 9]),
        new("US", "United States", "1", [10]),
        new("CA", "Canada", "1", [10]),
        new("DE", "Germany", "49", [6, 7, 8, 9, 10, 11]),
        new("FR", "France", "33", [9]),
        new("IT", "Italy", "39", [9, 10]),
        new("ES", "Spain", "34", [9]),
        new("PT", "Portugal", "351", [9]),
        new("NL", "Netherlands", "31", [9]),
        new("BE", "Belgium", "32", [8, 9]),
        new("CH", "Switzerland", "41", [9]),
        new("AT", "Austria", "43", [10, 11]),
        new("SE", "Sweden", "46", [7, 8, 9]),
        new("NO", "Norway", "47", [8]),
        new("DK", "Denmark", "45", [8]),
        new("FI", "Finland", "358", [9, 10]),
        new("PL", "Poland", "48", [9]),
        new("CZ", "Czechia", "420", [9]),
        new("GR", "Greece", "30", [10]),
        new("RO", "Romania", "40", [9]),
        new("HU", "Hungary", "36", [9]),
        new("RU", "Russia", "7", [10]),
        new("UA", "Ukraine", "380", [9]),
        new("IN", "India", "91", [10]),
        new("PK", "Pakistan", "92", [10]),
        new("BD", "Bangladesh", "880", [10]),
        new("ID", "Indonesia", "62", [9, 10, 11, 12]),
        new("MY", "Malaysia", "60", [9, 10]),
        new("SG", "Singapore", "65", [8]),
        new("PH", "Philippines", "63", [10]),
        new("TH", "Thailand", "66", [9]),
        new("VN", "Vietnam", "84", [9]),
        new("CN", "China", "86", [11]),
        new("HK", "Hong Kong", "852", [8]),
        new("JP", "Japan", "81", [10]),
        new("KR", "South Korea", "82", [9, 10]),
        new("AU", "Australia", "61", [9]),
        new("NZ", "New Zealand", "64", [8, 9, 10]),
        new("BR", "Brazil", "55", [10, 11]),
        new("MX", "Mexico", "52", [10]),
        new("AR", "Argentina", "54", [10]),
        new("CL", "Chile", "56", [9]),
        new("CO", "Colombia", "57", [10]),
        new("ZA", "South Africa", "27", [9]),
        new("NG", "Nigeria", "234", [10]),
        new("KE", "Kenya", "254", [9]),
        new("GH", "Ghana", "233", [9]),
        new("ET", "Ethiopia", "251", [9]),
        new("TZ", "Tanzania", "255", [9]),
        new("UG", "Uganda", "256", [9])
    ];

    private static readonly Dictionary<string, PhoneCountry> ByCode =
        All.ToDictionary(c => c.Code, StringComparer.OrdinalIgnoreCase);

    /// <summary>Longest code first, so +20 is tried before +2 and +971 before +97.</summary>
    private static readonly PhoneCountry[] ByCallingCode =
        All.OrderByDescending(c => c.CallingCode.Length).ToArray();

    /// <summary>The country a two letter code names, or null when the table does not know it.</summary>
    public static PhoneCountry? Of(string? code) =>
        string.IsNullOrWhiteSpace(code) ? null : ByCode.GetValueOrDefault(code.Trim());

    /// <summary>
    /// The country a number already carries, read from the calling code at its front. This is not a guess: the person
    /// wrote the code, and every country's numbers start with its own. Null when the number starts with a code the
    /// table does not know, which is a number to store unchecked rather than to refuse.
    /// </summary>
    public static PhoneCountry? Carried(string digits) =>
        ByCallingCode.FirstOrDefault(c => digits.StartsWith(c.CallingCode, StringComparison.Ordinal));
}
