using System.Security.Claims;
using Enhance.Api.Data;
using Enhance.Api.Features.Permissions;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Appointments;

/// <summary>Who is asking, and whether their answer covers the whole team or only their own book.</summary>
public sealed record AppointmentAccess(Guid ViewerId, bool SeesEveryone);

/// <summary>
/// One answer to "whose appointments may this person see", for every surface that can show somebody else's diary:
/// the team calendar, the viewings list and the sales desk. It is the ordinary component permission
/// (<see cref="ComponentRegistry.AdminAppointmentsAll"/>) read through the ordinary resolver, so an admin grants and
/// withdraws it on the privileges screen they already use and there is no second copy of the rule to drift.
///
/// A broker keeps their own calendar without any switch: what the switch buys is the rest of the team's.
/// </summary>
public static class AppointmentScope
{
    public static async Task<AppointmentAccess?> ResolveAsync(AppDbContext db, ClaimsPrincipal principal,
        CancellationToken ct)
    {
        if (!Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var viewer)) return null;

        var roles = principal.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList();
        var seesEveryone = await ComponentResolver.HoldsAsync(db, viewer, roles, ComponentRegistry.AdminAppointmentsAll, ct);
        return new AppointmentAccess(viewer, seesEveryone);
    }

    /// <summary>True when this caller may open the diary of the person they named.</summary>
    public static bool Covers(AppointmentAccess access, Guid? brokerId) =>
        brokerId is not { } asked || asked == access.ViewerId || access.SeesEveryone;

    /// <summary>
    /// The person whose book is being read: the one asked for, the caller when they hold no team privilege, or null
    /// for the whole team. Null is a real answer and means "everyone", including appointments nobody owns yet.
    /// </summary>
    public static Guid? Target(AppointmentAccess access, Guid? brokerId) =>
        brokerId ?? (access.SeesEveryone ? null : access.ViewerId);
}
