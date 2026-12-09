namespace Enhance.Api.Infrastructure.Configuration;

/// <summary>
/// The numbers the owner side is allowed on. They are settings rather than constants because they are the market's
/// rules and not the software's: Abu Dhabi caps a unit at three brokers and a permit at one to three months, Saudi
/// requires the owner's approval of the brokerage contract, and a market that changes its rule should change a value
/// in appsettings and not a table.
/// </summary>
public sealed class OwnershipOptions
{
    /// <summary>The market's own day. An appointment ends at the end of its last day here, not at midnight UTC.</summary>
    public string TimeZone { get; set; } = "Africa/Cairo";

    public int MinAppointmentMonths { get; set; } = 1;
    public int MaxAppointmentMonths { get; set; } = 3;

    /// <summary>How many companies may hold a live appointment on one unit at the same time.</summary>
    public int MaxCompaniesPerUnit { get; set; } = 3;

    public decimal MaxCommissionPercent { get; set; } = 10m;

    /// <summary>How many days before the last day the owner and the company are nudged.</summary>
    public int NudgeDays { get; set; } = 7;

    private TimeZoneInfo? _zone;

    public TimeZoneInfo Zone
    {
        get
        {
            if (_zone is not null) return _zone;
            try
            {
                _zone = TimeZoneInfo.FindSystemTimeZoneById(TimeZone);
            }
            catch (TimeZoneNotFoundException)
            {
                _zone = TimeZoneInfo.Utc;
            }
            catch (InvalidTimeZoneException)
            {
                _zone = TimeZoneInfo.Utc;
            }

            return _zone;
        }
    }

    public Domain.Validation.AppointmentTerms Terms => new()
    {
        MinMonths = MinAppointmentMonths,
        MaxMonths = MaxAppointmentMonths,
        MaxCompaniesPerUnit = MaxCompaniesPerUnit,
        MaxCommissionPercent = MaxCommissionPercent,
        NudgeDays = NudgeDays
    };

    /// <summary>Today in the market's own day, which is what a start date is written against.</summary>
    public DateOnly Today(DateTimeOffset now) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Zone).DateTime);
}
