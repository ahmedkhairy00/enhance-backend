using System.Security.Claims;
using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Features.Permissions;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Teams;

/// <summary>One team as the admin screen lists it: who manages it, how many people are on it, and who they are.</summary>
public sealed record TeamDto(Guid Id, string Name, bool IsActive, Guid? ManagerUserId, string? ManagerName,
    int MemberCount, IReadOnlyList<TeamMemberDto> Members, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record TeamMemberDto(Guid Id, string FullName, string? Email, string[] Roles);

/// <summary>Creating or editing a team. <c>ManagerUserId</c> null means the team has no manager yet.</summary>
public sealed record TeamRequest(string Name, Guid? ManagerUserId = null, bool? IsActive = null);

/// <summary>Moving a person into a team, or out of one when <c>TeamId</c> is null.</summary>
public sealed record MemberTeamRequest(Guid? TeamId);

/// <summary>
/// The teams a workspace works in: an admin makes one, names the manager, and moves people in and out of it.
///
/// This is the record and the membership only. It changes no answer anywhere else yet: a team that exists does not
/// scope a single read until the boundary is switched on route by route, which is deliberate, because a scoping
/// mistake shows one team another team's data.
///
/// Membership lives on the person (<see cref="AppUser.TeamId"/>), not in a join table, so moving somebody is one
/// column and every read follows the current value. A person is on one team; a team has one manager.
/// </summary>
public static class TeamEndpoints
{
    public static IEndpointRouteBuilder MapTeamEndpoints(this IEndpointRouteBuilder app)
    {
        var teams = app.MapGroup("/admin/teams").WithTags("Admin: Teams")
            .RequireAuthorization("Admin")
            .RequireComponent(ComponentRegistry.AdminTeams);

        // Reading a team is the manager's: he runs one, and the whole point of teams is that he sees his own. The
        // group above stays the admin's for creating, renaming and deleting, because that is structure, not work.
        // Every read below is scoped to the caller through TeamScope, so a manager sees the team he manages and the
        // team he is on, and never the workspace's other teams.
        var teamsRead = app.MapGroup("/admin/teams").WithTags("Admin: Teams")
            .RequireAuthorization("Manager")
            .RequireComponent(ComponentRegistry.AdminTeams);

        teamsRead.MapGet("/", async (AppDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
        {
            var access = await TeamScope.ResolveAsync(db, principal, ct);
            var query = db.Teams.AsNoTracking().Include(t => t.Manager).AsQueryable();
            if (access is { SeesAll: false })
            {
                var mine = await TeamScope.TeamOfUserAsync(db, access.ViewerId, ct);
                var viewer = access.ViewerId;
                query = query.Where(t => t.ManagerUserId == viewer || (mine != null && t.Id == mine));
            }

            var rows = await query.OrderBy(t => t.Name).ToListAsync(ct);
            var members = await MembersAsync(db, ct);
            return Results.Ok(rows.Select(t => ToDto(t, members)).ToList());
        })
        .WithName("ListTeams");

        teamsRead.MapGet("/{id:guid}", async (Guid id, AppDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
        {
            var team = await db.Teams.AsNoTracking().Include(t => t.Manager).FirstOrDefaultAsync(t => t.Id == id, ct);
            if (team is null) return ApiResults.NotFound("Team not found.");

            var access = await TeamScope.ResolveAsync(db, principal, ct);
            if (access is { SeesAll: false })
            {
                var mine = await TeamScope.TeamOfUserAsync(db, access.ViewerId, ct);
                var visible = team.ManagerUserId == access.ViewerId || (mine is { } own && own == team.Id);
                // Not "forbidden": a manager is not told that a team he may not read exists.
                if (!visible) return ApiResults.NotFound("Team not found.");
            }

            return Results.Ok(ToDto(team, await MembersAsync(db, ct)));
        })
        .WithName("GetTeam");

        teams.MapPost("/", async (TeamRequest request, AppDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
        {
            var name = (request.Name ?? string.Empty).Trim();
            if (name.Length == 0) return ApiResults.BadRequest("name is required.");
            if (name.Length > 120) return ApiResults.BadRequest("name must be at most 120 characters.");

            if (await NameTakenAsync(db, name, null, ct))
                return ApiResults.Conflict($"A team called '{name}' already exists in this workspace.");

            if (request.ManagerUserId is { } managerId)
            {
                var problem = await ManagerProblemAsync(db, managerId, null, ct);
                if (problem is not null) return problem;
            }

            var team = new Team
            {
                Name = name,
                ManagerUserId = request.ManagerUserId,
                IsActive = request.IsActive ?? true
            };
            db.Teams.Add(team);
            // A unique index is a guarantee, not a message. The checks above catch the ordinary cases; this catches the
            // ones they cannot see, including a database still carrying an index the model no longer declares. A person
            // who can trigger it gets a conflict they can act on, never a 500.
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                return ApiResults.Conflict(
                    $"'{name}' could not be saved: this workspace already has a team by that name, or a rule this database "
                    + "still enforces for its manager. Reload the list and try again.");
            }

            var created = await db.Teams.AsNoTracking().Include(t => t.Manager).FirstAsync(t => t.Id == team.Id, ct);
            return Results.Created($"/api/admin/teams/{team.Id}", ToDto(created, await MembersAsync(db, ct)));
        })
        .WithName("CreateTeam");

        teams.MapPut("/{id:guid}", async (Guid id, TeamRequest request, AppDbContext db, CancellationToken ct) =>
        {
            var team = await db.Teams.Include(t => t.Manager).FirstOrDefaultAsync(t => t.Id == id, ct);
            if (team is null) return ApiResults.NotFound("Team not found.");

            var name = (request.Name ?? string.Empty).Trim();
            if (name.Length == 0) return ApiResults.BadRequest("name is required.");
            if (name.Length > 120) return ApiResults.BadRequest("name must be at most 120 characters.");

            if (await NameTakenAsync(db, name, id, ct))
                return ApiResults.Conflict($"A team called '{name}' already exists in this workspace.");

            if (request.ManagerUserId is { } managerId)
            {
                var problem = await ManagerProblemAsync(db, managerId, id, ct);
                if (problem is not null) return problem;
            }

            team.Name = name;
            team.ManagerUserId = request.ManagerUserId;
            if (request.IsActive is { } active) team.IsActive = active;
            team.UpdatedAt = DateTimeOffset.UtcNow;
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                return ApiResults.Conflict(
                    $"'{name}' could not be saved: this workspace already has a team by that name, or a rule this database "
                    + "still enforces for its manager. Reload the list and try again.");
            }

            var saved = await db.Teams.AsNoTracking().Include(t => t.Manager).FirstAsync(t => t.Id == team.Id, ct);
            return Results.Ok(ToDto(saved, await MembersAsync(db, ct)));
        })
        .WithName("UpdateTeam");

        // Deleting a team is not deleting its people or their work: the members come off the team and keep their
        // records, and the team's row is marked deleted like every other record with commercial meaning.
        teams.MapDelete("/{id:guid}", async (Guid id, AppDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
        {
            var team = await db.Teams.FirstOrDefaultAsync(t => t.Id == id, ct);
            if (team is null) return ApiResults.NotFound("Team not found.");

            var members = await db.Users.Where(u => u.TeamId == id).ToListAsync(ct);
            foreach (var member in members) member.TeamId = null;

            team.DeletedAt = DateTimeOffset.UtcNow;
            team.DeletedByUserId = CurrentUserId(principal);
            team.DeletedReason = "Team removed";
            team.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);

            return Results.NoContent();
        })
        .WithName("DeleteTeam");

        // Moving a person: into a team, or out of one when teamId is null. The scoping reads this column on every
        // request, so the change is live from that person's next request and nothing has to be recalculated.
        app.MapPut("/admin/users/{id:guid}/team", async (Guid id, MemberTeamRequest request, AppDbContext db,
            CancellationToken ct) =>
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
            if (user is null) return ApiResults.NotFound("That person is not in this workspace.");

            if (request.TeamId is { } teamId)
            {
                var team = await db.Teams.AsNoTracking().FirstOrDefaultAsync(t => t.Id == teamId, ct);
                if (team is null) return ApiResults.NotFound("That team is not in this workspace.");
                if (!team.IsActive) return ApiResults.BadRequest($"'{team.Name}' is not active, so nobody can be moved onto it.");
            }

            user.TeamId = request.TeamId;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        })
        .WithName("SetUserTeam")
        .RequireAuthorization("Admin")
        .RequireComponent(ComponentRegistry.AdminTeams);

        return app;
    }

    // ---------------------------------------------------------------- rules

    /// <summary>Every member of every team, in one read, so the list does not ask once per team.</summary>
    private static async Task<List<(Guid TeamId, TeamMemberDto Member)>> MembersAsync(AppDbContext db, CancellationToken ct)
    {
        var rows = await db.Users.AsNoTracking()
            .Where(u => u.TeamId != null)
            .Select(u => new { u.Id, u.FullName, u.Email, TeamId = u.TeamId!.Value })
            .ToListAsync(ct);
        if (rows.Count == 0) return new List<(Guid, TeamMemberDto)>();

        var ids = rows.Select(r => r.Id).ToList();
        var roles = await (from ur in db.UserRoles
                           join r in db.Roles on ur.RoleId equals r.Id
                           where ids.Contains(ur.UserId)
                           select new { ur.UserId, Role = r.Name }).ToListAsync(ct);

        return rows
            .Select(r => (r.TeamId, new TeamMemberDto(r.Id, r.FullName, r.Email,
                roles.Where(x => x.UserId == r.Id).Select(x => x.Role ?? string.Empty).ToArray())))
            .ToList();
    }

    private static TeamDto ToDto(Team team, List<(Guid TeamId, TeamMemberDto Member)> members)
    {
        var mine = members.Where(m => m.TeamId == team.Id).Select(m => m.Member).OrderBy(m => m.FullName).ToList();
        return new TeamDto(team.Id, team.Name, team.IsActive, team.ManagerUserId, team.Manager?.FullName,
            mine.Count, mine, team.CreatedAt, team.UpdatedAt);
    }

    /// <summary>A team name is unique in a workspace regardless of casing: "North" and "north" are one team.</summary>
    private static async Task<bool> NameTakenAsync(AppDbContext db, string name, Guid? exceptId, CancellationToken ct)
    {
        var wanted = name.ToLower();
        var names = await db.Teams.AsNoTracking()
            .Where(t => exceptId == null || t.Id != exceptId)
            .Select(t => t.Name)
            .ToListAsync(ct);
        return names.Any(n => n.ToLower() == wanted);
    }

    /// <summary>
    /// Why this person cannot manage that team, or null when they can: they have to be in the workspace, active, and
    /// hold the Manager role (or be an Admin), and they cannot already manage another team.
    /// </summary>
    private static async Task<IResult?> ManagerProblemAsync(AppDbContext db, Guid managerId, Guid? teamId, CancellationToken ct)
    {
        var manager = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == managerId, ct);
        if (manager is null) return ApiResults.NotFound("That person is not in this workspace.");
        if (!manager.IsActive) return ApiResults.BadRequest("That person is not active, so they cannot manage a team.");

        var roles = await (from ur in db.UserRoles
                           join r in db.Roles on ur.RoleId equals r.Id
                           where ur.UserId == managerId
                           select r.Name).ToListAsync(ct);
        if (!roles.Any(r => string.Equals(r, "Manager", StringComparison.OrdinalIgnoreCase)
                         || string.Equals(r, "Admin", StringComparison.OrdinalIgnoreCase)))
            return ApiResults.BadRequest("A team is managed by a Manager or an Admin, and that person is neither.");

        var already = await db.Teams.AsNoTracking()
            .Where(t => t.ManagerUserId == managerId && (teamId == null || t.Id != teamId))
            .Select(t => t.Name)
            .FirstOrDefaultAsync(ct);
        if (already is not null)
            return ApiResults.Conflict($"{manager.FullName} already manages '{already}'. A person manages one team.");

        return null;
    }

    private static Guid? CurrentUserId(ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
}
