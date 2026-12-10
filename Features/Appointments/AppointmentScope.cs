using System.Security.Claims;
using Enhance.Api.Data;
using Enhance.Api.Features.Teams;

namespace Enhance.Api.Features.Appointments;

/// <summary>
/// One answer to "whose appointments may this person see", for every surface that can show somebody else's diary:
/// the team calendar, the viewings list and the sales desk. The boundary itself lives in <see cref="TeamScope"/>,
/// which reads the caller's team on every request; what this adds is the team calendar's own switch
/// (<see cref="ComponentRegistry.AdminAppointmentsAll"/>) - a manager's team is the ceiling, and the switch decides
/// whether they read the whole of it or only their own book inside it.
///
/// A broker keeps their own calendar without any switch: what the switch buys is the rest of the team's.
/// </summary>
public static class AppointmentScope
{
    public static Task<TeamAccess?> ResolveAsync(AppDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
        TeamScope.ResolveAsync(db, principal, ct);

    /// <summary>True when this caller may open the diary of the person they named.</summary>
    public static bool Covers(TeamAccess access, Guid? brokerId) =>
        brokerId is not { } asked || access.CoversPerson(asked);

    /// <summary>
    /// The person whose book is being read: the one asked for, the caller when they see only themselves, or null for
    /// everyone they can see. Null is a real answer and means "the whole team", including work nobody owns yet.
    /// </summary>
    public static Guid? Target(TeamAccess access, Guid? brokerId) => access.Target(brokerId);
}
