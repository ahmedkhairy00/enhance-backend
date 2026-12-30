using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Enhance.Api.Domain;

namespace Enhance.Api.Features.Contracts;

/// <summary>One named value a template may ask for, with the words that describe it on the two shipped languages.</summary>
public sealed record ContractPlaceholderEntry(string Key, string LabelEn, string LabelAr, string SampleEn, string SampleAr);

/// <summary>
/// A piece of a frozen line: either the template's own words or one value that was dropped into them. <c>IsValue</c>
/// is what tells a reader to give this piece its own direction instead of the line's.
/// </summary>
public sealed record ContractLinePart(string Text, bool IsValue);

/// <summary>One line of a frozen body, in the direction its own words call for, with its parts kept apart.</summary>
public sealed record ContractLine(string Direction, IReadOnlyList<ContractLinePart> Parts);

/// <summary>
/// The contract body is the workspace's own wording with named holes in it. This is the closed list of holes:
/// a template may only ask for something on this list, and the editor offers nothing else, so a typo is refused when
/// the template is saved instead of printing an empty space on a signed page.
///
/// The catalogue is also what the API publishes at /api/admin/contracts/placeholders, so the screen and the renderer
/// can never disagree about what a token means.
/// </summary>
public static class ContractPlaceholders
{
    public static readonly IReadOnlyList<ContractPlaceholderEntry> All = new List<ContractPlaceholderEntry>
    {
        new("reference", "Contract number", "رقم العقد", "CN-2026-0001", "CN-2026-0001"),
        new("type", "Contract type (sale, rent or commercial)", "نوع العقد (بيع أو إيجار أو إيجار تجاري)", "Sale", "بيع"),
        new("status", "Contract status", "حالة العقد", "Draft", "مسودة"),
        new("issueDate", "Issue date", "تاريخ التحرير", "17 January 2026", "17 يناير 2026"),
        new("startDate", "Start date", "تاريخ البداية", "1 February 2026", "1 فبراير 2026"),
        new("endDate", "End date", "تاريخ النهاية", "31 January 2027", "31 يناير 2027"),

        new("workspaceName", "Workspace name", "اسم الشركة", "Enhance", "إنهانس"),
        new("workspaceAddress", "Workspace address", "عنوان الشركة", "12 Nile Street, Giza", "١٢ شارع النيل، الجيزة"),

        new("unitTitle", "Unit title", "اسم الوحدة", "Apartment A-12, Hyde Park", "شقة A-12، هايد بارك"),
        new("unitType", "Unit type", "نوع الوحدة", "Apartment", "شقة"),
        new("unitArea", "Unit area in square metres", "مساحة الوحدة بالمتر المربع", "145", "145"),
        new("unitBedrooms", "Bedrooms", "عدد غرف النوم", "3", "3"),
        new("unitBathrooms", "Bathrooms", "عدد الحمامات", "2", "2"),
        new("unitAddress", "Unit address", "عنوان الوحدة", "Building 4, New Cairo", "مبنى 4، القاهرة الجديدة"),
        new("unitCity", "City", "المدينة", "Cairo", "القاهرة"),
        new("unitDistrict", "District", "الحي", "New Cairo", "القاهرة الجديدة"),
        new("projectName", "Project name", "اسم المشروع", "The Grove", "ذا جروف"),

        new("sellerName", "Seller or landlord name", "اسم البائع أو المؤجر", "Enhance for Real Estate", "إنهانس للعقارات"),
        new("sellerIdentifier", "Seller registration or ID", "السجل أو رقم هوية البائع", "CR 12345", "س.ت 12345"),
        new("sellerAddress", "Seller address", "عنوان البائع", "12 Nile Street, Giza", "١٢ شارع النيل، الجيزة"),
        new("sellerRepresentative", "Seller representative", "ممثل البائع", "Ahmed Khairy", "أحمد خيري"),

        new("buyerName", "Buyer or tenant name", "اسم المشتري أو المستأجر", "Sara Hassan", "سارة حسن"),
        new("buyerIdentifier", "Buyer national ID or passport", "الرقم القومي أو جواز السفر للمشتري", "29001011201234", "29001011201234"),
        new("buyerAddress", "Buyer address", "عنوان المشتري", "6 El Nasr Road, Cairo", "6 شارع النصر، القاهرة"),
        new("buyerPhone", "Buyer phone", "هاتف المشتري", "+20 100 000 0000", "+20 100 000 0000"),

        new("totalAmount", "Total amount", "المبلغ الإجمالي", "2,500,000", "2,500,000"),
        new("currency", "Currency code", "رمز العملة", "EGP", "ج.م"),
        new("depositAmount", "Deposit amount", "قيمة المقدم", "250,000", "250,000"),
        new("installmentCount", "Number of instalments", "عدد الأقساط", "24", "24"),
        new("installmentAmount", "Amount of each instalment", "قيمة القسط", "93,750", "93,750"),
        new("paymentTerms", "Payment terms, as written on the contract", "شروط السداد كما تكتب في العقد",
            "10% on signing, the balance in 24 quarterly instalments", "10% عند التوقيع والباقي على 24 قسطا ربع سنوي"),

        new("agentName", "The salesperson this contract belongs to", "اسم المسؤول عن العقد", "Ahmed Khairy", "أحمد خيري")
    };

    private static readonly Regex Token = new(@"\{\{\s*([A-Za-z0-9_]+)\s*\}\}", RegexOptions.Compiled);

    public static bool Exists(string key) =>
        All.Any(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase));

    public static ContractPlaceholderEntry? Entry(string key) =>
        All.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>Every token in a body that the catalogue does not know, in the order it appears, without duplicates.</summary>
    public static IReadOnlyList<string> Unknown(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return Array.Empty<string>();
        var unknown = new List<string>();
        foreach (System.Text.RegularExpressions.Match match in Token.Matches(body))
        {
            var key = match.Groups[1].Value;
            if (!Exists(key) && !unknown.Contains(key, StringComparer.OrdinalIgnoreCase)) unknown.Add(key);
        }
        return unknown;
    }

    /// <summary>
    /// The record's values under the catalogue's keys. A field the record does not carry becomes an empty string:
    /// a placeholder that resolved to "{{buyerPhone}}" on a signed page would be worse than a blank line.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Values(Contract contract, string language, string workspaceName,
        string? workspaceAddress)
    {
        var arabic = language.StartsWith("ar", StringComparison.OrdinalIgnoreCase);
        var property = contract.Property;
        var money = (decimal? amount) => amount is null ? string.Empty : amount.Value.ToString("#,##0.##", CultureInfo.InvariantCulture);

        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["reference"] = contract.ReferenceNumber,
            ["type"] = contract.Type switch
            {
                ContractType.Sale => arabic ? "بيع" : "Sale",
                ContractType.Rent => arabic ? "إيجار" : "Rent",
                _ => arabic ? "إيجار تجاري" : "Commercial lease"
            },
            ["status"] = StatusLabel(contract.Status, arabic),
            ["issueDate"] = Date(contract.IssueDate, arabic),
            ["startDate"] = Date(contract.StartDate, arabic),
            ["endDate"] = Date(contract.EndDate, arabic),

            ["workspaceName"] = workspaceName,
            ["workspaceAddress"] = workspaceAddress ?? string.Empty,

            ["unitTitle"] = property?.Title ?? string.Empty,
            ["unitType"] = property is null ? string.Empty : (arabic ? UnitTypeAr(property.Type) : property.Type.ToString()),
            ["unitArea"] = property is null ? string.Empty : property.AreaSqm.ToString("#.##", CultureInfo.InvariantCulture),
            ["unitBedrooms"] = property is null ? string.Empty : property.Bedrooms.ToString(CultureInfo.InvariantCulture),
            ["unitBathrooms"] = property is null ? string.Empty : property.Bathrooms.ToString(CultureInfo.InvariantCulture),
            ["unitAddress"] = property?.Address ?? string.Empty,
            ["unitCity"] = property?.City ?? string.Empty,
            ["unitDistrict"] = property?.District ?? string.Empty,
            ["projectName"] = property?.Project?.Name ?? string.Empty,

            ["sellerName"] = contract.SellerName,
            ["sellerIdentifier"] = contract.SellerIdentifier ?? string.Empty,
            ["sellerAddress"] = contract.SellerAddress ?? string.Empty,
            ["sellerRepresentative"] = contract.SellerRepresentative ?? string.Empty,

            ["buyerName"] = contract.BuyerName,
            ["buyerIdentifier"] = contract.BuyerIdentifier ?? string.Empty,
            ["buyerAddress"] = contract.BuyerAddress ?? string.Empty,
            ["buyerPhone"] = contract.BuyerPhone ?? string.Empty,

            ["totalAmount"] = money(contract.TotalAmount),
            // On an Arabic page the currency is the Arabic symbol: an "EGP" beside a number is a second left-to-right
            // run in a right-to-left sentence, and the two runs then trade places around the number.
            ["currency"] = arabic ? ArabicCurrency(contract.Currency) : contract.Currency,
            ["depositAmount"] = money(contract.DepositAmount),
            ["installmentCount"] = contract.InstallmentCount?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            ["installmentAmount"] = money(contract.InstallmentAmount),
            ["paymentTerms"] = contract.PaymentTerms ?? string.Empty,

            ["agentName"] = contract.Owner?.FullName ?? string.Empty
        };
    }

    /// <summary>
    /// The first-strong isolate. A value dropped into a sentence carries its own direction, and this is what stops the
    /// sentence from reordering around it: "شروط السداد: 10% at signing" keeps the Arabic label where the template put
    /// it and the English value where the label points, instead of the two runs trading places. The renderer is told,
    /// never left to guess from the first strong character of the line.
    /// </summary>
    public const char FirstStrongIsolate = '\u2068';

    /// <summary>Closes an isolate. A value with no close would swallow the rest of the sentence.</summary>
    public const char PopDirectionalIsolate = '\u2069';

    /// <summary>
    /// Replaces every known token; an unknown one is left exactly as it was so the caller can report it. Each value
    /// that resolved to something is wrapped in an isolate pair here, at the moment the copy is frozen, so the stored
    /// text carries the direction of its own parts and every reader of it - the print view, the PDF, a copy pasted
    /// into a mail later - shows the same order. An empty value is not wrapped: two markers around nothing would
    /// leave an invisible pair in the middle of a signed sentence.
    /// </summary>
    public static string Render(string? body, IReadOnlyDictionary<string, string> values)
    {
        if (string.IsNullOrWhiteSpace(body)) return string.Empty;

        // A template written on Windows carries CRLF; the print view and the PDF both split on a plain newline.
        var text = body.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            // A clause the workspace marked optional goes with its own words, and a line that carried nothing but a
            // value the record does not have goes too: a blank line, or a label with nothing after it, is what a
            // reader takes for a mistake on a page somebody signs.
            var line = Tidy(DropEmptyValues(ExpandSegments(raw, values), values));
            if (raw.Trim().Length > 0 && Nothing(line)) continue;
            lines.Add(line);
        }
        return string.Join("\n", lines).Trim();
    }

    /// <summary>
    /// A clause the template offers only when it has something to say: <c>[[, within {{projectName}}]]</c> is printed
    /// without its brackets when every value inside it has one, and dropped whole - words, comma and space - when one
    /// of them is empty. The brackets never reach a printed page, which is why a body that uses them may only be
    /// saved on a build that knows this rule.
    /// </summary>
    private static readonly Regex Segment = new(@"\[\[(.*?)\]\]", RegexOptions.Compiled | RegexOptions.Singleline);

    private static string ExpandSegments(string line, IReadOnlyDictionary<string, string> values) =>
        Segment.Replace(line, match =>
        {
            var inner = match.Groups[1].Value;
            foreach (System.Text.RegularExpressions.Match token in Token.Matches(inner))
            {
                var key = token.Groups[1].Value;
                if (!values.TryGetValue(key, out var value) || string.IsNullOrEmpty(value)) return string.Empty;
            }
            return inner;
        });

    /// <summary>
    /// The words that introduce a value leave with it. "Telephone: " in front of nothing is a label pointing at a
    /// hole, so the label, the value and the separator that joined it to the sentence all go; the tidy pass then
    /// closes the gap so the sentence still reads as one.
    /// </summary>
    private static string DropEmptyValues(string line, IReadOnlyDictionary<string, string> values)
    {
        var result = line;

        // One empty value at a time, re-reading the line after each removal: a match's position belongs to the string
        // it was found in, and removing an earlier value moves everything after it.
        while (true)
        {
            var handled = false;
            foreach (System.Text.RegularExpressions.Match match in Token.Matches(result))
            {
                var key = match.Groups[1].Value;
                if (!values.TryGetValue(key, out var value) || !string.IsNullOrEmpty(value)) continue;

                // A value that is not there takes the phrase around it with it. Wording cannot know which of a
                // brokerage's unit fields will be blank, so `within the project (the "{{projectName}}" development)`
                // prints as if that clause was never written when the project is not named: the brackets, the words
                // that introduce them, and the clause they sit in all go together.
                var parenthetical = ParentheticalAround(result, match.Index, match.Length);
                if (parenthetical is not null)
                {
                    var from = parenthetical.Value.Index;
                    var clauseStart = result.LastIndexOf(',', Math.Max(0, from - 1));
                    if (clauseStart >= 0 && !result[clauseStart..from].Contains(FirstStrongIsolate))
                        from = clauseStart;
                    result = result.Remove(from, parenthetical.Value.Index + parenthetical.Value.Length - from);
                    handled = true;
                    break;
                }

                // Otherwise the separator that introduced it goes too, so a list reads "at Sheikh Zayed, Giza" rather
                // than "at, Sheikh Zayed, Giza".
                var labelled = new Regex(@"(?:^|(?<=[,;،:]))[ \t]*[^,;،:]{1,60}:[ \t]*" + Regex.Escape(match.Value) + @"[ \t]*");
                if (labelled.IsMatch(result)) { result = labelled.Replace(result, string.Empty, 1); handled = true; break; }
                var introduced = new Regex(@"[,;،][ \t]*" + Regex.Escape(match.Value) + @"[ \t]*");
                if (introduced.IsMatch(result)) { result = introduced.Replace(result, string.Empty, 1); handled = true; break; }
                var trailing = new Regex(Regex.Escape(match.Value) + @"[ \t]*[,;،][ \t]*");
                result = trailing.IsMatch(result) ? trailing.Replace(result, string.Empty, 1) : result.Replace(match.Value, string.Empty);
                handled = true;
                break;
            }
            if (!handled) break;
        }

        foreach (System.Text.RegularExpressions.Match match in Token.Matches(result))
        {
            var key = match.Groups[1].Value;
            if (!values.TryGetValue(key, out var value) || string.IsNullOrEmpty(value)) continue;
            result = result.Replace(match.Value, $"{FirstStrongIsolate}{value}{PopDirectionalIsolate}");
        }
        return result;
    }

    /// <summary>
    /// The bracketed phrase a value sits inside, when it sits inside one and the brackets hold nothing else of
    /// substance. Returned as a span so the caller can take the whole phrase out rather than leaving "()" behind.
    /// </summary>
    private static (int Index, int Length)? ParentheticalAround(string line, int index, int length)
    {
        var open = line.LastIndexOf('(', index);
        if (open < 0) return null;
        var close = line.IndexOf(')', index + length);
        if (close < 0) return null;
        // Nothing may close before the value or open inside it, or this is not the phrase the value sits in.
        if (line.IndexOf(')', open) < index + length) return null;
        if (line.LastIndexOf('(', index + length) > open) return null;
        return (open, close - open + 1);
    }

    private static string Tidy(string line)
    {
        var result = line;
        for (var pass = 0; pass < 2; pass++)
        {
            result = Regex.Replace(result, @"([,;،])[ \t]*([,;،])", "$1");
            result = Regex.Replace(result, @"[,;،]+[ \t]*(?=[.])", string.Empty);
        }
        result = Regex.Replace(result, @":[ \t]*[,;،]+[ \t]*", ": ");
        // A preposition never takes a comma after it: "at, Sheikh Zayed" is the seam an emptied address leaves.
        result = Regex.Replace(result, @"\b(at|in|of|on|by|from|within|with|under|for|في|على|من|إلى)[ \t]*[,;،][ \t]*", "$1 ");
        // Brackets and quotes left holding nothing, and a determiner with nothing after it, go as well.
        result = Regex.Replace(result, "\\([ \\t]*\\)|\\[[ \\t]*\\]|\"[ \\t]*\"|«[ \\t]*»", string.Empty);
        result = Regex.Replace(result, @"\([ \t]*(the|a|an|ال)[ \t]*\)", string.Empty, RegexOptions.IgnoreCase);
        result = Regex.Replace(result, @"[ \t]{2,}", " ");
        result = Regex.Replace(result, @"[,;،][ \t]*([,;،.])", "$1");
        result = Regex.Replace(result, @"[ \t]{2,}", " ");
        result = Regex.Replace(result, @"[ \t]+([,;،.])", "$1");
        result = Regex.Replace(result, @"^[ \t]*[,;،.]+[ \t]*", string.Empty);
        result = Regex.Replace(result, @"[ \t]{2,}", " ");
        return result.TrimEnd();
    }

    /// <summary>A line left with nothing but punctuation carries no fact: it is dropped rather than printed.</summary>
    private static bool Nothing(string line)
    {
        var trimmed = line.Trim();
        if (trimmed.Length == 0) return true;
        foreach (var character in trimmed)
        {
            if (character is not (',' or ';' or '،' or '.' or ':' or '-' or '–' or '—' or ' ')) return false;
        }
        return true;
    }

    /// <summary>
    /// One line of a frozen copy, cut at the isolate boundaries: the words the template wrote, and the values that were
    /// dropped into them, so a reader can give each value its own direction instead of re-deciding the whole line.
    /// The markers themselves are not part of either part.
    /// </summary>
    public static IReadOnlyList<ContractLinePart> Parts(string line)
    {
        var parts = new List<ContractLinePart>();
        var builder = new StringBuilder();
        var inValue = false;

        void Flush()
        {
            if (builder.Length == 0) return;
            parts.Add(new ContractLinePart(builder.ToString(), inValue));
            builder.Clear();
        }

        foreach (var character in line ?? string.Empty)
        {
            if (character == FirstStrongIsolate)
            {
                Flush();
                inValue = true;
                continue;
            }
            if (character == PopDirectionalIsolate)
            {
                Flush();
                inValue = false;
                continue;
            }
            builder.Append(character);
        }
        Flush();
        return parts;
    }

    /// <summary>The same text without the markers, for a place that must count characters: a search index, a length limit.</summary>
    public static string Plain(string? text) =>
        string.IsNullOrEmpty(text) ? string.Empty : text.Replace(FirstStrongIsolate.ToString(), string.Empty)
            .Replace(PopDirectionalIsolate.ToString(), string.Empty);

    /// <summary>
    /// A frozen body cut into the lines a print view draws, each line carrying the direction it should be laid out in.
    /// The direction comes from the line's own words, not from the page: a line of English inside an Arabic contract
    /// still starts on the left. Values are left out of the count, because a value is the guest in the sentence - an
    /// English unit title in an Arabic line must not turn the Arabic line around.
    /// </summary>
    public static IReadOnlyList<ContractLine> Sheet(string? body, string documentDirection)
    {
        var lines = new List<ContractLine>();
        foreach (var line in Lines(body))
        {
            var parts = Parts(line);
            var words = string.Concat(parts.Where(part => !part.IsValue).Select(part => part.Text));
            if (words.Trim().Length == 0) words = string.Concat(parts.Select(part => part.Text));
            lines.Add(new ContractLine(Direction(words, documentDirection), parts));
        }
        return lines;
    }

    /// <summary>
    /// Right to left when the line's letters are mostly Arabic, left to right when they are mostly Latin, and the page's
    /// own direction when the line carries no letters to judge (a rule, a number, a blank line).
    /// </summary>
    public static string Direction(string? text, string fallback)
    {
        var arabic = 0;
        var latin = 0;
        foreach (var character in text ?? string.Empty)
        {
            if (character >= '\u0600' && character <= '\u06FF') arabic++;
            else if (character is >= '\u0750' and <= '\u077F') arabic++;
            else if (character is >= '\uFB50' and <= '\uFDFF') arabic++;
            else if (character is >= '\uFE70' and <= '\uFEFF') arabic++;
            else if (character is >= 'A' and <= 'Z') latin++;
            else if (character is >= 'a' and <= 'z') latin++;
            else if (character >= '\u00C0' && character <= '\u024F') latin++;
        }
        if (arabic > latin) return "rtl";
        if (latin > arabic) return "ltr";
        return string.Equals(fallback, "rtl", StringComparison.OrdinalIgnoreCase) ? "rtl" : "ltr";
    }

    public static string StatusLabel(ContractStatus status, bool arabic) => status switch
    {
        ContractStatus.Draft => arabic ? "مسودة" : "Draft",
        ContractStatus.Issued => arabic ? "صادر" : "Issued",
        ContractStatus.Signed => arabic ? "موقّع" : "Signed",
        ContractStatus.Cancelled => arabic ? "ملغي" : "Cancelled",
        _ => status.ToString()
    };

    private static string UnitTypeAr(PropertyType type) => type switch
    {
        PropertyType.Apartment => "شقة",
        PropertyType.Villa => "فيلا",
        PropertyType.Penthouse => "بنتهاوس",
        PropertyType.Townhouse => "تاون هاوس",
        PropertyType.Duplex => "دوبلكس",
        PropertyType.Office => "مكتب",
        PropertyType.Chalet => "شاليه",
        _ => type.ToString()
    };

    /// <summary>
    /// A date the way the language writes it. The digits stay Latin in both languages: a contract number and an
    /// amount are read the same by a bank, a notary and a printer, and Arabic-Indic digits on one page and Latin on
    /// the next is how a total gets mistyped.
    /// </summary>
    /// <summary>
    /// The day a copy was frozen, written the way the page's own language writes a date and without a clock: a time
    /// on the footer of a signed paper reads like a system stamp, and the moment that matters is the one in the body.
    /// </summary>
    public static string FrozenDate(DateTimeOffset moment, bool arabic) =>
        Date(DateOnly.FromDateTime(moment.ToOffset(TimeSpan.FromHours(2)).DateTime), arabic);

    private static string Date(DateOnly? date, bool arabic)
    {
        if (date is null) return string.Empty;
        var value = date.Value.ToDateTime(TimeOnly.MinValue);
        if (arabic)
        {
            var culture = ArabicCulture();
            return value.ToString("d MMMM yyyy", culture);
        }
        return value.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
    }

    /// <summary>The currency as an Arabic page writes it. A code with no symbol here is left as it is.</summary>
    private static string ArabicCurrency(string? code) => (code ?? string.Empty).Trim().ToUpperInvariant() switch
    {
        "EGP" => "ج.م",
        "USD" => "دولار",
        "EUR" => "يورو",
        "SAR" => "ر.س",
        "AED" => "د.إ",
        "GBP" => "ج.إسترليني",
        var other => other
    };


    private static CultureInfo ArabicCulture()
    {
        try
        {
            var culture = new CultureInfo("ar-EG");
            // Month names in Arabic, digits in Latin, so the numbers on the page match the numbers in the record.
            culture.NumberFormat.DigitSubstitution = DigitShapes.None;
            return culture;
        }
        catch (CultureNotFoundException)
        {
            // A host built with invariant globalization has no month names to give; the date still has to print.
            return CultureInfo.InvariantCulture;
        }
    }

    /// <summary>A body split into the lines a print view and a PDF draw, so both show the same thing.</summary>
    public static IReadOnlyList<string> Lines(string? body) =>
        string.IsNullOrWhiteSpace(body)
            ? Array.Empty<string>()
            : body.Replace("\r\n", "\n").Split('\n').Select(line => line.TrimEnd()).ToList();

    /// <summary>The placeholders a workspace can start from, rendered with the sample values, as a readable sheet.</summary>
    public static string Describe(IEnumerable<ContractPlaceholderEntry> placeholders, bool arabic)
    {
        var builder = new StringBuilder();
        foreach (var placeholder in placeholders)
        {
            builder.Append("{{").Append(placeholder.Key).Append("}} — ")
                .Append(arabic ? placeholder.LabelAr : placeholder.LabelEn)
                .Append(" (").Append(arabic ? placeholder.SampleAr : placeholder.SampleEn).Append(")\n");
        }
        return builder.ToString().TrimEnd();
    }
}
