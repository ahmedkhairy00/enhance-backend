using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Email;

/// <summary>One address a campaign would mail, with the name to greet it by when the workspace has one.</summary>
public sealed record CampaignAddressee(string Email, string? Name);

/// <summary>
/// Who a campaign reaches, worked out once for every caller that needs the answer: the number the composer shows,
/// the test send, and the worker that mails the list. If these ever diverged the screen would promise one audience
/// and the send would reach another, which is the failure this class exists to make impossible.
///
/// <para>The audience is the group (<see cref="AudienceKind"/>) narrowed by the teams the campaign names
/// (<see cref="CampaignTarget"/>). Both are read from the campaign record; the people themselves are read from the
/// model now, not from anything frozen when the campaign was written.</para>
/// </summary>
public static class CampaignAudience
{
    public static async Task<IReadOnlyList<CampaignAddressee>> ResolveAsync(AppDbContext db, EmailCampaign campaign,
        CancellationToken ct)
    {
        var result = new List<CampaignAddressee>();

        // The second line: the same rule the composer and the write enforce, applied at the moment the list is built,
        // so a campaign queued before the rule existed cannot mail a workspace from a broker's account. Nothing is
        // sent and the campaign completes with no recipients: a refusal that stops a broker mailing a workspace is
        // worth more than a log line nobody reads at three in the morning.
        var composerRoles = await (
            from userRole in db.UserRoles
            join role in db.Roles on userRole.RoleId equals role.Id
            where userRole.UserId == campaign.CreatedByUserId
            select role.Name).ToListAsync(ct);
        if (!CampaignAudienceRules.MayUse(composerRoles, campaign.Audience))
            return result;

        // The teams the campaign names and the people on them. Null is "no team named", the whole workspace.
        var members = await CampaignTarget.MemberIdsAsync(db, CampaignTarget.Of(campaign), ct);

        // A broker's campaign is his own book and nothing else. The target narrows a workspace-wide sender; it cannot
        // widen a broker, and "no team named" must not turn his audience into the whole workspace's customers: the
        // composer counts his book, and a count that is smaller than the send is a client of a colleague receiving a
        // message from somebody they never dealt with. The same boundary every team-scoped screen shows him.
        var ownBookOnly = !CampaignAudienceRules.ComposesForTheWorkspace(composerRoles);

        if (campaign.Audience is AudienceKind.Users or AudienceKind.Everyone)
        {
            var userQuery = db.Users.AsNoTracking().Where(u => u.IsActive && u.Email != null);
            if (members is not null) userQuery = userQuery.Where(u => members.Contains(u.Id));
            var users = await userQuery
                .Select(u => new { u.Email, u.FullName })
                .ToListAsync(ct);
            result.AddRange(users.Select(u => new CampaignAddressee(u.Email!, u.FullName)));
        }

        if (campaign.Audience is AudienceKind.Leads or AudienceKind.Everyone)
        {
            // Closed is out, like spam. Every other list in the product treats closed as done - routing, the
            // next-step list and the leaderboard all exclude it - so a campaign addressed to leads that still reached
            // them was the one place the product disagreed with itself. A closed deal is still a client and mailing
            // past clients may well be the point, but that deserves its own audience with its own name rather than
            // being inherited by accident inside leads.
            var leadQuery = db.Leads.AsNoTracking()
                .Where(l => l.Status != LeadStatus.Spam && l.Status != LeadStatus.Closed);
            if (ownBookOnly) leadQuery = leadQuery.Where(l => l.OwnerId == campaign.CreatedByUserId);
            if (members is not null) leadQuery = leadQuery.Where(l => l.OwnerId != null && members.Contains(l.OwnerId.Value));
            var leads = await leadQuery
                .Select(l => new { l.Email, l.Name })
                .ToListAsync(ct);
            result.AddRange(leads.Select(l => new CampaignAddressee(l.Email, l.Name)));
        }

        // The VIP list: leads an admin marked, never one the system guessed. Spam stays out whatever the mark says.
        if (campaign.Audience is AudienceKind.Vip)
        {
            var vipQuery = db.Leads.AsNoTracking().Where(l => l.IsVip && l.Status != LeadStatus.Spam);
            if (ownBookOnly) vipQuery = vipQuery.Where(l => l.OwnerId == campaign.CreatedByUserId);
            if (members is not null) vipQuery = vipQuery.Where(l => l.OwnerId != null && members.Contains(l.OwnerId.Value));
            var vips = await vipQuery
                .Select(l => new { l.Email, l.Name })
                .ToListAsync(ct);
            result.AddRange(vips.Select(l => new CampaignAddressee(l.Email, l.Name)));
        }

        // A role audience is the workspace's own team: everyone active holding that one role.
        if (campaign.Audience is AudienceKind.Role && !string.IsNullOrWhiteSpace(campaign.AudienceRole))
        {
            var role = await db.Roles.AsNoTracking()
                .FirstOrDefaultAsync(r => r.Name != null && r.Name.ToLower() == campaign.AudienceRole.ToLower(), ct);
            if (role is not null)
            {
                var inRole = await db.UserRoles.AsNoTracking().Where(ur => ur.RoleId == role.Id).Select(ur => ur.UserId).ToListAsync(ct);
                if (members is not null) inRole = inRole.Where(id => members.Contains(id)).ToList();
                var people = await db.Users.AsNoTracking()
                    .Where(u => u.IsActive && u.Email != null && inRole.Contains(u.Id))
                    .Select(u => new { u.Email, u.FullName })
                    .ToListAsync(ct);
                result.AddRange(people.Select(u => new CampaignAddressee(u.Email!, u.FullName)));
            }
        }

        if (campaign.Audience is AudienceKind.Custom && !string.IsNullOrWhiteSpace(campaign.CustomRecipients))
        {
            foreach (var raw in campaign.CustomRecipients.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var email = raw.Trim();
                if (email.Contains('@')) result.Add(new CampaignAddressee(email, null));
            }
        }

        // One address, one message. A person reachable through two targeted teams, or holding an enquiry in two
        // teams' books, is one recipient: the target narrows who is asked, never how many times somebody is written
        // to. Collapsed here rather than at the sender, so the count and the list are the same list.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var addressees = new List<CampaignAddressee>(result.Count);
        foreach (var row in result)
        {
            if (string.IsNullOrWhiteSpace(row.Email)) continue;
            var email = row.Email.Trim();
            if (!seen.Add(email)) continue;
            addressees.Add(new CampaignAddressee(email, string.IsNullOrWhiteSpace(row.Name) ? null : row.Name.Trim()));
        }
        return addressees;
    }
}
