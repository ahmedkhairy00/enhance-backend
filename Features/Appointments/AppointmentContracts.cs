using Enhance.Api.Features.Viewings;

namespace Enhance.Api.Features.Appointments;

/// <summary>
/// Booking an appointment from the back office: the unit, the person it is for, and when. <c>BrokerId</c> is whose
/// diary it lands on; left out, it lands on the caller's own.
/// </summary>
public sealed record AppointmentBookingRequest(Guid PropertyId, Guid? BrokerId, string Name, string Email,
    string? Phone, DateTimeOffset StartsAt, string? Notes);

/// <summary>A new time for an appointment that already exists. The unit and the person stay where they are.</summary>
public sealed record AppointmentMoveRequest(DateTimeOffset StartsAt);

/// <summary>One person whose appointments the calendar can show, with how many of them fall inside the range.</summary>
public sealed record AppointmentBrokerDto(Guid Id, string Name, string? AvatarUrl, string Role, int Count);

/// <summary>One day of the grid. Empty days are sent too, so the screen never has to guess at a gap.</summary>
public sealed record AppointmentDayDto(string Date, IReadOnlyList<ViewingDto> Appointments);

/// <summary>
/// A whole calendar screen in one answer: the range, whose appointments it covers, the people on it and the days.
/// <c>BrokerId</c> is the scope that was actually applied, so a screen that asked for one person and was given the
/// team can tell the difference; null means everyone that caller can see, including work nobody owns yet.
///
/// <c>CanSeeEveryone</c> means the caller's answer is wider than their own book, which is what the team grid, the
/// chips and the colleague list are for. Since teams it is the team and not the company: a manager holding the team
/// calendar reads their team, and only the admin reads every team.
/// </summary>
public sealed record AppointmentCalendarDto(string TimeZone, DateTimeOffset From, DateTimeOffset To,
    Guid ViewerId, bool CanSeeEveryone, Guid? BrokerId, int Unassigned, int Total,
    IReadOnlyList<AppointmentBrokerDto> Brokers, IReadOnlyList<AppointmentDayDto> Days);
