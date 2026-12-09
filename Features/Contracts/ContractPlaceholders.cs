using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Enhance.Api.Domain;

namespace Enhance.Api.Features.Contracts;

/// <summary>One named value a template may ask for, with the words that describe it on the two shipped languages.</summary>
public sealed record ContractPlaceholderEntry(string Key, string LabelEn, string LabelAr, string SampleEn, string SampleAr);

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
        new("type", "Contract type (sale or rent)", "نوع العقد (بيع أو إيجار)", "Sale", "بيع"),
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
            ["type"] = contract.Type == ContractType.Sale ? (arabic ? "بيع" : "Sale") : (arabic ? "إيجار" : "Rent"),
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
            ["currency"] = contract.Currency,
            ["depositAmount"] = money(contract.DepositAmount),
            ["installmentCount"] = contract.InstallmentCount?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            ["installmentAmount"] = money(contract.InstallmentAmount),
            ["paymentTerms"] = contract.PaymentTerms ?? string.Empty,

            ["agentName"] = contract.Owner?.FullName ?? string.Empty
        };
    }

    /// <summary>Replaces every known token; an unknown one is left exactly as it was so the caller can report it.</summary>
    public static string Render(string? body, IReadOnlyDictionary<string, string> values)
    {
        if (string.IsNullOrWhiteSpace(body)) return string.Empty;
        var text = Token.Replace(body, match =>
        {
            var key = match.Groups[1].Value;
            return values.TryGetValue(key, out var value) ? value : match.Value;
        });

        // A template written on Windows carries CRLF; the print view and the PDF both split on a plain newline.
        return text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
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
