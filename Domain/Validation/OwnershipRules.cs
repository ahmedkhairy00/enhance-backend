using System.Globalization;
using System.Text;

namespace Enhance.Api.Domain.Validation;

/// <summary>
/// A refused move, with a stable code and a sentence a person can read. The API turns the code into the response and
/// the tests assert on it, so a rule that stops being enforced shows up as a changed code rather than as a quietly
/// different answer.
/// </summary>
public sealed record Refusal(string Code, string Message);

/// <summary>The codes. One spelling each, used by the rules, the services and the tests.</summary>
public static class Refusals
{
    public const string UnitNeedsIdentity = "unit.needsIdentity";
    public const string UnitAlreadyRegistered = "unit.alreadyRegistered";
    public const string UnitNotYours = "unit.notYours";
    public const string UnitNotFound = "unit.notFound";
    public const string OwnerNotVerified = "owner.notVerified";
    public const string OwnerCannotPublish = "owner.cannotPublish";
    public const string PriceOutOfRange = "price.outOfRange";
    public const string PriceRequestAlreadyPending = "price.requestAlreadyPending";
    public const string PriceRequestNotPending = "price.requestNotPending";
    public const string CompanyCannotSetPrice = "price.companyCannotSetPrice";
    public const string CompanyNotVerified = "company.notVerified";
    public const string NoLiveAppointment = "appointment.none";
    public const string AppointmentNotYours = "appointment.notYours";
    public const string ExclusiveAppointmentHeld = "appointment.exclusiveHeld";
    public const string TooManyCompaniesAppointed = "appointment.tooMany";
    public const string AppointmentTermOutOfRange = "appointment.term";
    public const string AppointmentInThePast = "appointment.past";
    public const string CommissionOutOfRange = "appointment.commission";
    public const string AppointmentAlreadyDecided = "appointment.alreadyDecided";
    public const string AppointmentAlreadyLive = "appointment.alreadyLive";
    public const string AppointmentPending = "appointment.pending";
    public const string OfferTermNotOffered = "offer.term";
    public const string OfferOutOfRange = "offer.range";
    public const string OfferNeedsBuyer = "offer.needsBuyer";
    public const string OfferNotVisible = "offer.notVisible";
    public const string EnquiryNeedsBuyer = "enquiry.needsBuyer";
    public const string ListingNotLinkedToUnit = "listing.notLinked";

    public static Refusal Of(string code, string message) => new(code, message);
}

/// <summary>
/// The identity rules. Two of them decide whether the platform can answer "is this the same flat" and "is this the
/// same buyer", and both have to fold Arabic the way Egyptian owners actually type it: <c>١٢٣</c> is a unit number,
/// <c>أ</c> and <c>ا</c> are the same letter, and <c>0020 100 000 0000</c> and <c>+20 100 000 0000</c> are one phone.
/// </summary>
public static class UnitKey
{
    /// <summary>
    /// The dedup key for a unit. Project, building and unit number when the owner has them; otherwise the address and
    /// the area. The two shapes are prefixed differently so a flat can never collide with an address that happens to
    /// read the same.
    /// </summary>
    public static (string Key, UnitIdentitySource Source)? For(string? projectName, string? building, string? unitNumber,
        string? address, string? city, string? district, double areaSqm)
    {
        var number = Fold(unitNumber);
        var project = Fold(projectName);
        var block = Fold(building);

        if (number.Length > 0 && (project.Length > 0 || block.Length > 0))
            return ($"u:{project}|{block}|{number}", UnitIdentitySource.UnitNumber);

        var street = Fold(address);
        if (street.Length > 0 && areaSqm > 0)
            return ($"a:{Fold(city)}|{Fold(district)}|{street}|{Math.Round(areaSqm, 1).ToString("0.0", CultureInfo.InvariantCulture)}m2",
                UnitIdentitySource.Address);

        return null;
    }

    /// <summary>The buyer key: the phone when there is one, otherwise the email. One person, one key, whichever way they wrote it.</summary>
    public static string? Buyer(string? phone, string? email)
    {
        var digits = Digits(phone);
        if (digits.Length >= 8) return "p:" + digits;

        var mail = (email ?? string.Empty).Trim().ToLowerInvariant();
        return mail.Contains('@') ? "e:" + mail : null;
    }

    /// <summary>
    /// Lower case, Arabic-Indic digits to ASCII, alef and teh-marbuta folded, diacritics dropped, punctuation to
    /// spaces. Deliberately not a slug: an Arabic address stays Arabic, because a slugger would turn it into "item".
    /// </summary>
    public static string Fold(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;

        var text = new StringBuilder(value.Length);
        foreach (var raw in value.Trim())
        {
            var c = raw;

            if (c is >= '\u0660' and <= '\u0669') c = (char)('0' + (c - '\u0660'));
            else if (c is >= '\u06F0' and <= '\u06F9') c = (char)('0' + (c - '\u06F0'));
            else if (c is >= '\u0610' and <= '\u061A' or >= '\u064B' and <= '\u065F' or '\u0670'
                     or >= '\u06D6' and <= '\u06ED') continue;
            else if (c is '\u0623' or '\u0625' or '\u0622' or '\u0671') c = '\u0627'; // أ إ آ ٱ -> ا
            else if (c == '\u0649') c = '\u064A';                                    // ى -> ي
            else if (c == '\u0629') c = '\u0647';                                    // ة -> ه
            else if (c == '\u0624') c = '\u0648';                                    // ؤ -> و
            else if (c == '\u0626') c = '\u064A';                                    // ئ -> ي

            text.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
        }

        return string.Join(' ', text.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Digits only, with the country's trunk prefix folded so the same Egyptian number is one number.</summary>
    public static string Digits(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;

        var digits = new StringBuilder(value.Length);
        foreach (var raw in value)
        {
            if (raw is >= '\u0660' and <= '\u0669') digits.Append((char)('0' + (raw - '\u0660')));
            else if (raw is >= '\u06F0' and <= '\u06F9') digits.Append((char)('0' + (raw - '\u06F0')));
            else if (raw is >= '0' and <= '9') digits.Append(raw);
        }

        var number = digits.ToString();
        if (number.StartsWith("00", StringComparison.Ordinal)) number = number[2..];
        else if (number.Length == 11 && number[0] == '0') number = "20" + number[1..];
        else if (number.Length == 10 && number[0] == '1') number = "20" + number;

        return number;
    }
}

/// <summary>
/// The terms a discount is allowed on. Seven or fourteen days, as the product owner settled, and a cut that is a cut
/// rather than a re-pricing: past half the asking price the owner is not discounting, he has changed his number and
/// the market should see it.
/// </summary>
public static class OfferTerms
{
    public static readonly int[] Days = [7, 14];
    public const decimal MinPercent = 0.5m;
    public const decimal MaxPercent = 50m;

    public static bool IsOfferedTerm(DateTimeOffset createdAt, DateTimeOffset expiresAt) =>
        Days.Any(days => expiresAt == createdAt.AddDays(days));

    public static Refusal? Check(decimal percentage)
    {
        if (percentage < MinPercent || percentage > MaxPercent)
            return Refusals.Of(Refusals.OfferOutOfRange,
                $"A discount is between {MinPercent:0.#}% and {MaxPercent:0.#}% of the asking price. Anything larger is a new price, not an offer.");

        return null;
    }
}

/// <summary>
/// The terms an appointment is allowed on: one to three months, as Abu Dhabi's permit rule sets, and the same cap of
/// three companies on one unit. Both are the platform's settings, so a market with a different rule changes a number
/// and not a table.
/// </summary>
public sealed class AppointmentTerms
{
    public int MaxMonths { get; set; } = 3;
    public int MinMonths { get; set; } = 1;
    public int MaxCompaniesPerUnit { get; set; } = 3;
    public decimal MaxCommissionPercent { get; set; } = 10m;

    /// <summary>How long before the last day the owner and the company are nudged. One week is enough to renew or to stop advertising.</summary>
    public int NudgeDays { get; set; } = 7;

    public Refusal? CheckTerm(DateOnly start, DateOnly end)
    {
        if (end < start) return Refusals.Of(Refusals.AppointmentTermOutOfRange, "An appointment ends before it starts.");
        if (start.AddMonths(MinMonths).AddDays(-1) > end)
            return Refusals.Of(Refusals.AppointmentTermOutOfRange, $"An appointment runs for at least {MinMonths} month.");
        if (start.AddMonths(MaxMonths).AddDays(-1) < end)
            return Refusals.Of(Refusals.AppointmentTermOutOfRange, $"An appointment runs for at most {MaxMonths} months.");
        return null;
    }

    public Refusal? CheckCommission(decimal percent) =>
        percent < 0 || percent > MaxCommissionPercent
            ? Refusals.Of(Refusals.CommissionOutOfRange, $"Commission is between 0% and {MaxCommissionPercent:0.#}%.")
            : null;
}

/// <summary>
/// Where an appointment sits against its clock. The status column records what the owner decided; this records what
/// time has done since. Both are needed: a row that says Active and ended yesterday is lapsed, and the sweep that
/// unpublishes it is a convenience, not the rule. Every read that matters asks this, so a sweep that has not run yet
/// cannot leave a page advertising a flat nobody is appointed to sell.
/// </summary>
public static class AppointmentClock
{
    /// <summary>The last instant the appointment covers: the end of <see cref="UnitAppointment.EndDate"/> in the market's own day.</summary>
    public static DateTimeOffset ExpiresAt(UnitAppointment appointment, TimeZoneInfo zone)
    {
        var lastDay = appointment.EndDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        var offset = zone.GetUtcOffset(lastDay);
        return new DateTimeOffset(lastDay.AddDays(1), offset);
    }

    public static AppointmentPhase Phase(UnitAppointment appointment, DateTimeOffset now, TimeZoneInfo zone, int nudgeDays)
    {
        if (appointment.Status is AppointmentStatus.Declined or AppointmentStatus.Withdrawn) return AppointmentPhase.Lapsed;

        var expiresAt = ExpiresAt(appointment, zone);
        if (now >= expiresAt) return AppointmentPhase.Lapsed;

        var firstDay = appointment.StartDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        var startsAt = new DateTimeOffset(firstDay, zone.GetUtcOffset(firstDay));
        if (now < startsAt) return AppointmentPhase.NotStarted;

        return expiresAt - now <= TimeSpan.FromDays(nudgeDays) ? AppointmentPhase.Nudging : AppointmentPhase.Running;
    }

    /// <summary>
    /// Whether the appointment is a permission right now. This is the only thing the price mirror, the offer audience
    /// and the publish rule are allowed to ask: not <c>Status == Active</c>, which is true of a lapsed row until the
    /// sweep runs.
    /// </summary>
    public static bool IsLive(UnitAppointment appointment, DateTimeOffset now, TimeZoneInfo zone) =>
        appointment.Status == AppointmentStatus.Active &&
        Phase(appointment, now, zone, 0) is AppointmentPhase.Running or AppointmentPhase.Nudging;
}
