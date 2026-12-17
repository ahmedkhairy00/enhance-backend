using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Features.Teams;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Email;

/// <summary>
/// Which teams a campaign is addressed to, and who that turns out to be.
///
/// <para>A campaign carries a target, never a list of people. The teams it names are recorded when it is written or
/// queued; who is on them is read from the model at the moment the list is built, so somebody who joins a team before
/// the send is on it and somebody who leaves is not.</para>
///
/// <para>No team named is the whole workspace, which is what a campaign always meant. A named team brings the people
/// on it and the clients their book holds - the same boundary every other team-scoped screen reads, not a second
/// one. The manager of a team is part of it, because he runs its book, so a manager who runs one team and sits on
/// another is reachable through both and the send still mails him once.</para>
/// </summary>
public static class CampaignTarget
{
    /// <summary>How many teams one campaign may name. A longer target is a mistake, not an audience.</summary>
    public const int MaxTeams = 25;

    /// <summary>The team ids a stored value holds. Anything that is not an id is dropped rather than guessed at.</summary>
    public static IReadOnlyList<Guid> Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Array.Empty<Guid>();
        var ids = new List<Guid>();
        foreach (var part in raw.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            if (Guid.TryParse(part, out var id) && !ids.Contains(id)) ids.Add(id);
        return ids;
    }

    /// <summary>The stored form of a target. Null for the whole workspace, which is not a set of ids at all.</summary>
    public static string? Format(IEnumerable<Guid> ids)
    {
        var list = ids.Distinct().ToList();
        return list.Count == 0 ? null : string.Join(',', list);
    }

    /// <summary>
    /// The teams a stored campaign is addressed to. A campaign queued before a target could name more than one team
    /// carries the single team it was composed for, and keeps meaning that.
    /// </summary>
    public static IReadOnlyList<Guid> Of(EmailCampaign campaign) =>
        Parse(campaign.AudienceTeamIds) is { Count: > 0 } named
            ? named
            : campaign.TeamId is { } earlier ? new[] { earlier } : Array.Empty<Guid>();

    /// <summary>
    /// The target a send will use. An admin who named teams gets them; anybody else is held to the team they run, or
    /// the one they are on, exactly as a manager's campaign has always been. This is the one place that decides, so
    /// the number the composer shows and the list the worker builds cannot come from different targets.
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> ForSendAsync(AppDbContext db, TeamAccess access,
        IReadOnlyList<Guid> named, CancellationToken ct)
    {
        if (access.SeesAll) return named;

        var managed = await db.Teams.AsNoTracking()
            .Where(team => team.IsActive && team.ManagerUserId == access.ViewerId)
            .Select(team => (Guid?)team.Id).FirstOrDefaultAsync(ct);
        if (managed is { } id) return new[] { id };

        return await TeamScope.TeamOfUserAsync(db, access.ViewerId, ct) is { } own
            ? new[] { own }
            : Array.Empty<Guid>();
    }

    /// <summary>
    /// The teams of a target that still exist and are switched on. A team that was deleted or turned off keeps its id
    /// in the campaign's target - the record of what was asked for - but it is not a team the send may use.
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> LiveTeamsAsync(AppDbContext db, IReadOnlyCollection<Guid> teamIds,
        CancellationToken ct)
    {
        if (teamIds.Count == 0) return Array.Empty<Guid>();
        var ids = teamIds.ToList();
        return await db.Teams.AsNoTracking()
            .Where(team => ids.Contains(team.Id) && team.IsActive)
            .Select(team => team.Id)
            .ToListAsync(ct);
    }

    /// <summary>
    /// The people on those teams: every member, plus each team's manager. Null when no team is named, which is the
    /// whole workspace.
    ///
    /// <para>This is membership and nothing else. Whether a person is switched on, has an address, or is on the
    /// unsubscribe list is asked by the audience itself, with the same predicate every other screen uses.</para>
    /// </summary>
    public static async Task<HashSet<Guid>?> MemberIdsAsync(AppDbContext db, IReadOnlyCollection<Guid> teamIds,
        CancellationToken ct)
    {
        if (teamIds.Count == 0) return null;

        // A target that names no living team reaches nobody. It is not the whole workspace: only "no team was named"
        // means that, and widening an explicitly narrowed campaign is the one failure nobody can take back.
        var ids = (await LiveTeamsAsync(db, teamIds, ct)).ToList();
        if (ids.Count == 0) return new HashSet<Guid>();

        var members = await db.Users.AsNoTracking()
            .Where(user => user.TeamId != null && ids.Contains(user.TeamId.Value))
            .Select(user => user.Id)
            .ToListAsync(ct);
        var managers = await db.Teams.AsNoTracking()
            .Where(team => ids.Contains(team.Id) && team.ManagerUserId != null)
            .Select(team => team.ManagerUserId!.Value)
            .ToListAsync(ct);

        return members.Concat(managers).ToHashSet();
    }
}
