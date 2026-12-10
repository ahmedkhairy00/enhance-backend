using System.Security.Claims;
using Enhance.Api.Data;
using Enhance.Api.Features.Permissions;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Teams;

/// <summary>
/// Who is asking, and whose records their answer covers. Every surface that can show somebody else's work asks this
/// and nothing else, so the boundary is written once instead of once per screen.
///
/// <para><see cref="SeesAll"/> is the admin's answer, and everyone's in a workspace that has no teams yet: that
/// workspace is one team, which is exactly how the product worked before teams existed.</para>
///
/// <para><see cref="VisibleUserIds"/> is the ceiling: the caller plus the people on the team they manage. A privilege
/// like the team calendar widens a person inside that set, never across it.</para>
///
/// <para><see cref="ManagedMemberIds"/> is the set whose unassigned work the caller may pick up: a manager's team, and
/// nobody's for a broker. An unassigned record belongs to the team that owns the unit, so that is who it lands with.</para>
/// </summary>
public sealed record TeamAccess(Guid ViewerId, bool SeesAll, IReadOnlySet<Guid> VisibleUserIds,
    IReadOnlySet<Guid> ManagedMemberIds)
{
    /// <summary>True when this caller may see records that belong to that person.</summary>
    public bool CoversPerson(Guid personId) => SeesAll || VisibleUserIds.Contains(personId);

    /// <summary>True when this caller may see a record with that owner. No owner means unassigned, which is admin-only.</summary>
    public bool CoversOwner(Guid? ownerId) => ownerId is { } id ? CoversPerson(id) : SeesAll;

    /// <summary>True when an unassigned record belongs to this caller because its unit is worked by their team.</summary>
    public bool CoversUnassigned(Guid? unitAgentId) =>
        SeesAll || (unitAgentId is { } agent && ManagedMemberIds.Contains(agent));

    /// <summary>True when this caller reads more than their own book, which is what the team views are for.</summary>
    public bool SeesMoreThanSelf => SeesAll || VisibleUserIds.Count > 1;

    /// <summary>
    /// Whose book a screen is showing: the person asked for, the caller when they see only themselves, or null for
    /// "everyone I can see".
    /// </summary>
    public Guid? Target(Guid? asked) => asked ?? (SeesMoreThanSelf ? null : ViewerId);
}

/// <summary>
/// The one place the team boundary is decided. It reads the current membership on every request, so moving a person
/// between teams changes what they see on their next call and nothing has to be recalculated or invalidated.
///
/// <para>Two things decide an answer, and they are not the same thing. The team says whose records exist for this
/// person; the component privilege (<see cref="ComponentRegistry.AdminAppointmentsAll"/> and the rest) says whether
/// they read other people's at all. A manager holding the privilege reads their team and no further; a manager
/// without it reads their own book, exactly like a broker. Withdrawing the privilege from a role therefore still
/// means what it meant before teams: nobody outside that role reads anybody else's work.</para>
/// </summary>
public static class TeamScope
{
    /// <summary>The team a person is on right now, or null when they are on none.</summary>
    public static Task<Guid?> TeamOfUserAsync(AppDbContext db, Guid userId, CancellationToken ct) =>
        db.Users.AsNoTracking().Where(user => user.Id == userId).Select(user => user.TeamId)
            .FirstOrDefaultAsync(ct);

    /// <summary>
    /// True when the workspace has a team, which is what switches the boundary on. A workspace with none is one
    /// team, and every read keeps answering the way it did before teams existed.
    /// </summary>
    public static Task<bool> WorkspaceHasTeamsAsync(AppDbContext db, CancellationToken ct) =>
        db.Teams.AsNoTracking().AnyAsync(team => team.IsActive, ct);

    public static async Task<TeamAccess?> ResolveAsync(AppDbContext db, ClaimsPrincipal principal, CancellationToken ct)
    {
        if (!Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var viewer)) return null;

        var roles = principal.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList();
        var self = new HashSet<Guid> { viewer };
        var nobody = new HashSet<Guid>();

        // The admin is never scoped by a team, and is the only caller who sees records nobody owns.
        if (roles.Any(role => string.Equals(role, "Admin", StringComparison.OrdinalIgnoreCase)))
            return new TeamAccess(viewer, true, self, nobody);

        var holdsThePrivilege = await ComponentResolver.HoldsAsync(db, viewer, roles,
            ComponentRegistry.AdminAppointmentsAll, ct);

        var teams = await db.Teams.AsNoTracking()
            .Where(t => t.IsActive)
            .Select(t => new { t.Id, t.ManagerUserId })
            .ToListAsync(ct);

        if (teams.Count == 0)
        {
            // A workspace with no teams is one team: today's behaviour, unchanged, decided by the same component the
            // team calendar has always asked. Creating the first team is what switches the boundary on.
            return new TeamAccess(viewer, holdsThePrivilege, self, nobody);
        }

        // A team exists, so the ceiling is the team: a person on nobody's team reads their own book, and a manager
        // reads their team's - but only while they still hold the privilege that lets them read anybody else's.
        var managed = teams.FirstOrDefault(team => team.ManagerUserId == viewer);
        if (managed is null || !holdsThePrivilege) return new TeamAccess(viewer, false, self, nobody);

        var members = await db.Users.AsNoTracking()
            .Where(user => user.TeamId == managed.Id)
            .Select(user => user.Id)
            .ToListAsync(ct);

        var visible = new HashSet<Guid>(members) { viewer };
        return new TeamAccess(viewer, false, visible, visible);
    }
}
