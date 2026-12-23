using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Features.Teams;
using Enhance.Api.Infrastructure.Email;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Infrastructure.Leads;

/// <summary>
/// Decides who works an enquiry and tells that person. The property's own advisor wins, otherwise the
/// salesperson with the fewest open enquiries, so the load evens out instead of piling on one desk.
/// </summary>
/// <summary>One enquiry that moved, and where it landed.</summary>
public sealed record HandoverRow(Guid LeadId, string LeadName, Guid? OwnerId, string? OwnerName, string Reason);

/// <summary>What a handover did: how many found a new owner, how many went to the unassigned pool, and each one.</summary>
public sealed record HandoverResult(int Moved, int Unassigned, IReadOnlyList<HandoverRow> Leads);

public sealed class LeadRoutingService
{
    private readonly AppDbContext _db;
    private readonly IEmailSender _email;
    private readonly ILogger<LeadRoutingService> _log;
    private readonly bool _assignUnowned;

    public LeadRoutingService(AppDbContext db, IEmailSender email, ILogger<LeadRoutingService> log, IConfiguration config)
    {
        _db = db;
        _email = email;
        _log = log;
        _assignUnowned = config.GetValue("Routing:AssignToLeastLoadedWhenUnowned", true);
    }

    /// <summary>
    /// Who works this enquiry. <paramref name="excludeUserId"/> is the person being emptied: a handover must not hand
    /// the enquiry back to the person it is being taken from, so every rule below skips them.
    ///
    /// <para>Teams decide the fallback. The unit's own people still win - the project's owner, then the advisor on the
    /// unit - because that is who a visitor asked for. When neither is there, the enquiry goes inside the team that
    /// owns the unit, then to that team's manager, and only then to the admin: a workspace with teams does not spread
    /// one team's enquiries across another team's desks. A workspace with no teams keeps the rotation it had.</para>
    ///
    /// <para><paramref name="preferTeamId"/> is the team to keep a book in when the unit names none, which is what a
    /// handover passes: an account being emptied leaves its enquiries with its own team.</para>
    /// </summary>
    public async Task<(AppUser? Owner, string Reason)> PickOwnerAsync(Guid? propertyId, Guid? projectId = null,
        CancellationToken ct = default, Guid? excludeUserId = null, Guid? preferTeamId = null)
    {
        var ranked = await RankedOwnersAsync(propertyId, projectId, ct, excludeUserId, preferTeamId);
        return ranked.Count > 0 ? ranked[0] : (null, "Unowned: waiting for the admin to assign");
    }

    /// <summary>
    /// The same rule as <see cref="PickOwnerAsync"/>, read as an ordered list instead of one name. A viewing needs the
    /// whole list: the picker may only offer an hour when somebody could actually take it, and the booking takes the
    /// first of them who is free. One rule, two readings - the order here is the order the winner comes from.
    /// </summary>
    public async Task<IReadOnlyList<(AppUser Owner, string Reason)>> RankedOwnersAsync(Guid? propertyId,
        Guid? projectId = null, CancellationToken ct = default, Guid? excludeUserId = null, Guid? preferTeamId = null)
    {
        var ranked = new List<(AppUser Owner, string Reason)>();
        void Add(AppUser? person, string reason)
        {
            if (person is null || person.Id == excludeUserId) return;
            if (ranked.Any(row => row.Owner.Id == person.Id)) return;
            ranked.Add((person, reason));
        }

        // The project's owner comes first: the person who runs that development gets every enquiry on it,
        // whatever advisor happens to be listed on the individual unit.
        Guid? resolvedProject = projectId;
        Property? property = null;
        if (propertyId is not null)
        {
            property = await _db.Properties.AsNoTracking().Include(p => p.Agent)
                .FirstOrDefaultAsync(p => p.Id == propertyId, ct);
            resolvedProject ??= property?.ProjectId;
        }

        if (resolvedProject is not null)
        {
            var projectOwner = await _db.Projects.AsNoTracking().Include(p => p.Owner)
                .Where(p => p.Id == resolvedProject)
                .Select(p => p.Owner)
                .FirstOrDefaultAsync(ct);
            if (projectOwner is { IsActive: true } owner && owner.Id != excludeUserId)
                Add(owner, "Owner of the project");
        }

        if (property?.Agent is { IsActive: true } advisor && advisor.Id != excludeUserId)
            Add(advisor, "Advisor on the property");

        // Nothing owns it. By default it still goes to a salesperson, which is the behaviour that existed before;
        // set Routing:AssignToLeastLoadedWhenUnowned to false to leave it in the unassigned pool the admin hands out.
        if (!_assignUnowned) return ranked;

        if (await TeamScope.WorkspaceHasTeamsAsync(_db, ct))
        {
            // The team that owns the unit: the advisor's team, or the team of whoever runs the development. A
            // handover names the team to keep the book in when the unit itself names nobody.
            var teamId = property?.Agent?.TeamId ?? await ProjectOwnerTeamAsync(resolvedProject, ct) ?? preferTeamId;
            if (teamId is { } team)
            {
                var member = await LeastLoadedAsync(await StaffAsync(team, excludeUserId, ct), ct);
                if (member is not null)
                    Add(member, Describe(member, await OpenCountAsync(member.Id, ct), "on the team"));

                var manager = await TeamManagerAsync(team, excludeUserId, ct);
                if (manager is not null) Add(manager, "Manager of the team that owns the unit");

                // A team with no manager, and nobody on it free to take the work. It goes to the admin rather than to
                // another team's desk: the admin is told about every enquiry anyway, so a team without a manager
                // loses nothing by the enquiry landing on the desk that already has the copy.
                var fallbackAdmin = await LeastLoadedAsync(await AdminsAsync(excludeUserId, ct), ct);
                if (fallbackAdmin is not null)
                    Add(fallbackAdmin, "The team that owns the unit has no manager, so it goes to the admin");
            }

            // No team owns it, which is what a workspace-level enquiry looks like: it names no unit, so it has no
            // advisor's team and no development's team. It still belongs to a broker. Leaving it with the admin is how
            // every enquiry from a workspace's own contact page ends up on the owner's desk while the brokers get
            // none, so the least busy broker in the workspace is chosen across teams first.
            var broker = await LeastLoadedAsync(await PeopleInRoleAsync("Sales", excludeUserId, ct), ct);
            if (broker is not null)
                Add(broker, Describe(broker, await OpenCountAsync(broker.Id, ct), "across the workspace"));

            // A workspace with managers and no brokers: the manager carries the book himself rather than the enquiry
            // sitting on the owner's desk.
            var managerFree = await LeastLoadedAsync(await PeopleInRoleAsync("Manager", excludeUserId, ct), ct);
            if (managerFree is not null)
                Add(managerFree,
                    Describe(managerFree, await OpenCountAsync(managerFree.Id, ct), "across the workspace, no broker free"));

            // Nobody sells in this workspace at all: the admin is the last resort, not the first.
            var admin = await LeastLoadedAsync(await AdminsAsync(excludeUserId, ct), ct);
            if (admin is not null) Add(admin, "No salesperson is available, so it goes to the admin");

            return ranked;
        }

        var everyone = await _db.Users.AsNoTracking().Where(u => u.IsActive).ToListAsync(ct);
        if (everyone.Count == 0) return ranked;

        var candidates = await StaffAsync(null, excludeUserId, ct);
        if (candidates.Count == 0) candidates = everyone.Where(u => u.Id != excludeUserId).ToList();
        if (candidates.Count == 0) return ranked;

        var chosen = await LeastLoadedAsync(candidates, ct);
        if (chosen is null) return ranked;
        var load = await OpenCountAsync(chosen.Id, ct);
        Add(chosen, load == 0 ? "First in the rotation" : $"Least loaded ({load} open)");
        return ranked;
    }

    private static string Describe(AppUser person, int load, string where) =>
        load == 0 ? $"First in the rotation {where}" : $"Least loaded {where} ({load} open)";

    /// <summary>
    /// The active people in one role, oldest account first. Used where the choice is about what a person does rather
    /// than where they sit: a workspace-level enquiry belongs to a broker, and a manager only when there is no broker.
    /// </summary>
    private async Task<List<AppUser>> PeopleInRoleAsync(string roleName, Guid? excludeUserId, CancellationToken ct)
    {
        var roleIds = await (
            from userRole in _db.UserRoles
            join role in _db.Roles on userRole.RoleId equals role.Id
            where role.Name == roleName
            select userRole.UserId).ToListAsync(ct);

        var people = await _db.Users.AsNoTracking().Where(user => user.IsActive).ToListAsync(ct);
        return people.Where(user => roleIds.Contains(user.Id) && user.Id != excludeUserId).ToList();
    }

    /// <summary>The people who take enquiries on a team, or on the whole workspace when no team is named.</summary>
    private async Task<List<AppUser>> StaffAsync(Guid? teamId, Guid? excludeUserId, CancellationToken ct)
    {
        var staffIds = await (
            from userRole in _db.UserRoles
            join role in _db.Roles on userRole.RoleId equals role.Id
            where role.Name == "Sales" || role.Name == "Manager"
            select userRole.UserId).ToListAsync(ct);

        var query = _db.Users.AsNoTracking().Where(user => user.IsActive);
        if (teamId is { } team) query = query.Where(user => user.TeamId == team);

        var people = await query.ToListAsync(ct);
        return people.Where(user => staffIds.Contains(user.Id) && user.Id != excludeUserId).ToList();
    }

    /// <summary>The one person a team is managed by, when they are still able to take work.</summary>
    private async Task<AppUser?> TeamManagerAsync(Guid teamId, Guid? excludeUserId, CancellationToken ct)
    {
        var managerId = await _db.Teams.AsNoTracking()
            .Where(team => team.Id == teamId && team.IsActive)
            .Select(team => team.ManagerUserId)
            .FirstOrDefaultAsync(ct);
        if (managerId is not { } id || id == excludeUserId) return null;
        return await _db.Users.AsNoTracking().FirstOrDefaultAsync(user => user.Id == id && user.IsActive, ct);
    }

    private async Task<List<AppUser>> AdminsAsync(Guid? excludeUserId, CancellationToken ct)
    {
        var adminIds = await (
            from userRole in _db.UserRoles
            join role in _db.Roles on userRole.RoleId equals role.Id
            where role.Name == "Admin"
            select userRole.UserId).ToListAsync(ct);

        var admins = await _db.Users.AsNoTracking()
            .Where(user => user.IsActive && adminIds.Contains(user.Id))
            .ToListAsync(ct);
        return admins.Where(user => user.Id != excludeUserId).ToList();
    }

    /// <summary>The team of whoever runs the development, when the enquiry names a project.</summary>
    private async Task<Guid?> ProjectOwnerTeamAsync(Guid? projectId, CancellationToken ct)
    {
        if (projectId is not { } id) return null;
        return await _db.Projects.AsNoTracking()
            .Where(project => project.Id == id && project.Owner != null)
            .Select(project => project.Owner!.TeamId)
            .FirstOrDefaultAsync(ct);
    }

    private Task<int> OpenCountAsync(Guid userId, CancellationToken ct) =>
        _db.Leads.AsNoTracking().CountAsync(lead => lead.OwnerId == userId &&
                                                     lead.Status != LeadStatus.Closed && lead.Status != LeadStatus.Spam, ct);

    /// <summary>The least busy of a set, oldest account first on a tie so the choice does not wander.</summary>
    private async Task<AppUser?> LeastLoadedAsync(List<AppUser> candidates, CancellationToken ct)
    {
        if (candidates.Count == 0) return null;

        var openCounts = await _db.Leads.AsNoTracking()
            .Where(lead => lead.OwnerId != null && lead.Status != LeadStatus.Closed && lead.Status != LeadStatus.Spam)
            .GroupBy(lead => lead.OwnerId!.Value)
            .Select(group => new { OwnerId = group.Key, Count = group.Count() })
            .ToListAsync(ct);

        return candidates
            .OrderBy(user => openCounts.FirstOrDefault(row => row.OwnerId == user.Id)?.Count ?? 0)
            .ThenBy(user => user.CreatedAt)
            .First();
    }

    public async Task<AppUser?> AssignAsync(Lead lead, CancellationToken ct = default, Guid? excludeUserId = null,
        Guid? preferTeamId = null)
    {
        var (owner, reason) = await PickOwnerAsync(lead.PropertyId, lead.ProjectId, ct, excludeUserId, preferTeamId);
        if (owner is null) return null;

        lead.OwnerId = owner.Id;
        lead.AssignedAt = DateTimeOffset.UtcNow;
        lead.RoutingReason = reason;
        lead.NextStep ??= "Call the customer and confirm what they are looking for.";
        lead.NextStepDueAt ??= DateTimeOffset.UtcNow.AddDays(1);
        return owner;
    }

    /// <summary>
    /// Every open enquiry one person holds, moved off them by the same rules that route a new one, with the person
    /// being emptied left out so nothing comes back to them. When nobody else can take an enquiry it goes to the
    /// unassigned pool the admin already assigns from, which is the point of the whole thing: after this, no enquiry
    /// sits on an account nobody can sign in as, and none of them is invisible to the board.
    ///
    /// <para>Every move writes the same record a hand-made reassignment writes. The console tells the admin that a
    /// person who is switched off keeps their name on the enquiries they touched; a handover is the one moment that
    /// could make that false, and it did: the row changed owner and nothing on it said who held it before. The row is
    /// written here, with the name as it read at the time, so the record answers after the account is off the screen.</para>
    /// </summary>
    /// <param name="fromUserId">The person being emptied.</param>
    /// <param name="byUserId">The signed-in admin who pressed the button, or null when nothing human asked for it.</param>
    /// <param name="byUserName">Their name at the time, for the same reason the previous owner's is kept.</param>
    public async Task<HandoverResult> HandoverAsync(Guid fromUserId, Guid? byUserId = null, string? byUserName = null,
        CancellationToken ct = default)
    {
        var leads = await _db.Leads
            .Where(l => l.OwnerId == fromUserId && l.Status != LeadStatus.Closed && l.Status != LeadStatus.Spam)
            .OrderBy(l => l.CreatedAt)
            .ToListAsync(ct);

        // The book stays in the team it was worked in: an account being emptied hands its enquiries to its own
        // colleagues first, and only an enquiry whose unit names nobody falls through to the admin.
        var teamId = await TeamScope.TeamOfUserAsync(_db, fromUserId, ct);

        // The name as it reads now. The account is about to be switched off, so a join at read time would depend on a
        // row that is about to leave every screen; the record keeps its own copy instead.
        var fromName = await _db.Users.AsNoTracking()
            .Where(user => user.Id == fromUserId)
            .Select(user => user.FullName)
            .FirstOrDefaultAsync(ct) ?? string.Empty;

        var rows = new List<HandoverRow>(leads.Count);
        foreach (var lead in leads)
        {
            var owner = await AssignAsync(lead, ct, fromUserId, teamId);
            if (owner is null)
            {
                lead.OwnerId = null;
                lead.AssignedAt = null;
                lead.RoutingReason = "Unowned: waiting for the admin to assign";
            }

            _db.LeadAssignments.Add(new LeadAssignment
            {
                LeadId = lead.Id,
                FromOwnerId = fromUserId,
                FromOwnerName = fromName,
                ToOwnerId = lead.OwnerId,
                ByUserId = byUserId,
                ByUserName = byUserName ?? string.Empty,
                At = lead.AssignedAt ?? DateTimeOffset.UtcNow,
                Reason = lead.RoutingReason ?? string.Empty
            });

            rows.Add(new HandoverRow(lead.Id, lead.Name, lead.OwnerId, owner?.FullName, lead.RoutingReason ?? string.Empty));
        }

        await _db.SaveChangesAsync(ct);
        return new HandoverResult(rows.Count(r => r.OwnerId is not null), rows.Count(r => r.OwnerId is null), rows);
    }

    /// <summary>The conversation the assistant had, so the advisor opens with context rather than a name.</summary>
    private static string AssistantRows(Lead lead)
    {
        if (string.IsNullOrWhiteSpace(lead.AssistantContextJson)) return string.Empty;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(lead.AssistantContextJson);
            var root = doc.RootElement;
            string? Text(string name) => root.TryGetProperty(name, out var v) && v.ValueKind != System.Text.Json.JsonValueKind.Null ? v.ToString() : null;
            var rows = new List<string>();
            if (Text("budget") is { } budget) rows.Add($"<tr><td><strong>Budget</strong></td><td>{System.Net.WebUtility.HtmlEncode(budget)} {System.Net.WebUtility.HtmlEncode(Text("currency") ?? "")}</td></tr>");
            if (Text("location") is { } location) rows.Add($"<tr><td><strong>Looking in</strong></td><td>{System.Net.WebUtility.HtmlEncode(location)}</td></tr>");
            if (Text("beds") is { } beds) rows.Add($"<tr><td><strong>Bedrooms</strong></td><td>{System.Net.WebUtility.HtmlEncode(beds)}</td></tr>");
            if (Text("readiness") is { } readiness) rows.Add($"<tr><td><strong>Wants</strong></td><td>{System.Net.WebUtility.HtmlEncode(readiness)}</td></tr>");
            if (Text("preferredPropertyTitle") is { } unit) rows.Add($"<tr><td><strong>Unit discussed</strong></td><td>{System.Net.WebUtility.HtmlEncode(unit)}</td></tr>");
            if (root.TryGetProperty("transcript", out var transcript) && transcript.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                var lines = transcript.EnumerateArray().Select(l => System.Net.WebUtility.HtmlEncode(l.ToString())).ToList();
                if (lines.Count > 0) rows.Add($"<tr><td valign=\"top\"><strong>Conversation</strong></td><td>{string.Join("<br/>", lines)}</td></tr>");
            }
            return string.Join("\n              ", rows);
        }
        catch { return string.Empty; }
    }

    /// <summary>
    /// <summary>Who a copy is for. The same facts go to all three; only the opening line changes.</summary>
    private enum Audience { Owner, Admin, Team }

    /// <summary>
    /// The enquiry as an email body. One body, three audiences: the owner reads why it came to him, the admin reads
    /// that it arrived and whose desk it is on, a team's manager reads that one of theirs has it. Splitting the copy
    /// into three templates would let them drift, and the copies nobody opens are the ones that would go stale.
    /// </summary>
    private static string MailBody(Lead lead, string? propertyTitle, string? ownerName, Audience audience)
    {
        var who = audience switch
        {
            Audience.Owner => "A new enquiry is yours to work.",
            Audience.Team => $"A new enquiry came in on your team. {System.Net.WebUtility.HtmlEncode(ownerName ?? "Nobody")} has it.",
            _ => $"A new enquiry came in. {System.Net.WebUtility.HtmlEncode(ownerName ?? "Nobody")} has it."
        };
        var closing = audience == Audience.Owner
            ? "When you speak to them, tell them about the current offers on this project and set the next step in the back office."
            : audience == Audience.Team
                ? "It is on one of your team's desks. Open the enquiry board to see what is waiting on the team."
                : "Hand it to somebody else, or work it yourself, from the enquiry board.";
        return $"""
            <p>{who}</p>
            <table cellpadding="6" cellspacing="0" style="font-size:14px">
              <tr><td><strong>Name</strong></td><td>{System.Net.WebUtility.HtmlEncode(lead.Name)}</td></tr>
              <tr><td><strong>Email</strong></td><td>{System.Net.WebUtility.HtmlEncode(lead.Email)}</td></tr>
              <tr><td><strong>Phone</strong></td><td>{System.Net.WebUtility.HtmlEncode(lead.Phone ?? "not given")}</td></tr>
              <tr><td><strong>Property</strong></td><td>{System.Net.WebUtility.HtmlEncode(propertyTitle ?? "general enquiry")}</td></tr>
              {(audience == Audience.Owner ? $"<tr><td><strong>Why you</strong></td><td>{System.Net.WebUtility.HtmlEncode(LeadRoutingService.For(lead.RoutingReason))}</td></tr>" : "")}
              <tr><td><strong>Next step</strong></td><td>{System.Net.WebUtility.HtmlEncode(lead.NextStep ?? "Call the customer")}</td></tr>
              {AssistantRows(lead)}
            </table>
            <p>{(string.IsNullOrWhiteSpace(lead.Message) ? "" : "They wrote: " + System.Net.WebUtility.HtmlEncode(lead.Message))}</p>
            <p>{closing}</p>
            """;
    }

    /// <summary>
    /// Tells the person who owns the enquiry. Returns whether a message actually went out: the caller no longer has
    /// to guess, and a failure is logged as an error rather than a warning nobody reads.
    /// </summary>
    public async Task<IReadOnlyList<string>> NotifyOwnerAsync(Lead lead, AppUser owner, string? propertyTitle, string? brand, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(owner.Email)) return [];

        try
        {
            await _email.SendAsync(new EmailMessage(owner.Email, owner.FullName,
                $"New enquiry: {lead.Name} - {propertyTitle ?? "general"}",
                EmailTemplates.Wrap(brand ?? "Enhance", "An enquiry is assigned to you",
                    MailBody(lead, propertyTitle, owner.FullName, Audience.Owner), null, null)), ct);
            return [owner.Email];
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Could not notify {Owner} about lead {Lead}", owner.Email, lead.Id);
            return [];
        }
    }

    /// <summary>
    /// Tells the workspace's admin that an enquiry arrived, whoever it was routed to. This is the copy that was
    /// missing: until now the only message an enquiry produced went to the person it was assigned to, so a workspace
    /// whose enquiries are routed to a broker nobody watches - or to an account with an address that does not exist -
    /// heard nothing at all. The owner of the enquiry is skipped, so nobody gets the same message twice.
    /// </summary>
    public async Task<IReadOnlyList<string>> NotifyAdminAsync(Lead lead, AppUser? owner, string? propertyTitle, string? brand, CancellationToken ct = default)
    {
        var adminIds = await (
            from userRole in _db.UserRoles
            join role in _db.Roles on userRole.RoleId equals role.Id
            where role.Name == "Admin"
            select userRole.UserId).ToListAsync(ct);

        var admins = await _db.Users.AsNoTracking()
            .Where(user => user.IsActive && adminIds.Contains(user.Id))
            .ToListAsync(ct);

        var told = new List<string>();
        foreach (var admin in admins)
        {
            if (string.IsNullOrWhiteSpace(admin.Email)) continue;
            if (owner is not null && (admin.Id == owner.Id ||
                string.Equals(admin.Email, owner.Email, StringComparison.OrdinalIgnoreCase)))
                continue;

            try
            {
                await _email.SendAsync(new EmailMessage(admin.Email, admin.FullName,
                    $"New enquiry: {lead.Name} - {propertyTitle ?? "general"}",
                    EmailTemplates.Wrap(brand ?? "Enhance", "An enquiry came in",
                        MailBody(lead, propertyTitle, owner?.FullName, Audience.Admin), null, null)), ct);
                told.Add(admin.Email);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Could not tell {Admin} about lead {Lead}", admin.Email, lead.Id);
            }
        }

        return told;
    }

    /// <summary>
    /// The team that owns an enquiry: the team of the person holding it, or - while nobody does - the team that owns
    /// the unit it names, which is the same team the routing rule looks at when it decides who takes it.
    /// </summary>
    public async Task<Guid?> OwningTeamAsync(Lead lead, AppUser? owner, CancellationToken ct = default)
    {
        if (owner?.TeamId is { } ownerTeam) return ownerTeam;

        if (lead.PropertyId is { } propertyId)
        {
            var agentTeam = await _db.Properties.AsNoTracking()
                .Where(property => property.Id == propertyId && property.Agent != null)
                .Select(property => property.Agent!.TeamId)
                .FirstOrDefaultAsync(ct);
            if (agentTeam is { } team) return team;
        }

        if (lead.ProjectId is { } projectId)
        {
            var projectTeam = await _db.Projects.AsNoTracking()
                .Where(project => project.Id == projectId && project.Owner != null)
                .Select(project => project.Owner!.TeamId)
                .FirstOrDefaultAsync(ct);
            if (projectTeam is { } team) return team;
        }

        return null;
    }

    /// <summary>
    /// Tells the manager of the team that owns the enquiry. This is the half of the rule that was missing: an enquiry
    /// reached its owner and the workspace's admin, and the manager of the team working it heard nothing, so a team
    /// had no way of knowing what had landed on it.
    ///
    /// <para><paramref name="alreadyTold"/> is every address the enquiry has already reached in this pass. The manager
    /// is skipped when he is one of them, so a manager who owns the enquiry himself - or who is the admin - gets one
    /// message and not three. A team with no manager sends nothing: the admin already has that copy.</para>
    /// </summary>
    public async Task<IReadOnlyList<string>> NotifyTeamAsync(Lead lead, AppUser? owner, string? propertyTitle, string? brand,
        IReadOnlyCollection<string> alreadyTold, CancellationToken ct = default)
    {
        var told = new List<string>();
        if (await OwningTeamAsync(lead, owner, ct) is not { } teamId) return told;

        var managerId = await _db.Teams.AsNoTracking()
            .Where(team => team.Id == teamId && team.IsActive)
            .Select(team => team.ManagerUserId)
            .FirstOrDefaultAsync(ct);
        if (managerId is not { } id) return told;

        var manager = await _db.Users.AsNoTracking().FirstOrDefaultAsync(user => user.Id == id && user.IsActive, ct);
        if (manager is null || string.IsNullOrWhiteSpace(manager.Email)) return told;
        if (alreadyTold.Any(address => string.Equals(address, manager.Email, StringComparison.OrdinalIgnoreCase)))
            return told;

        try
        {
            await _email.SendAsync(new EmailMessage(manager.Email, manager.FullName,
                $"New enquiry: {lead.Name} - {propertyTitle ?? "general"}",
                EmailTemplates.Wrap(brand ?? "Enhance", "An enquiry came in on your team",
                    MailBody(lead, propertyTitle, owner?.FullName, Audience.Team), null, null)), ct);
            told.Add(manager.Email);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Could not tell the team manager {Manager} about lead {Lead}", manager.Email, lead.Id);
        }

        return told;
    }

    /// <summary>
    /// The reason a person reads, as opposed to the one the board keeps. The stored reason names the rule that ran
    /// ("Least loaded across the workspace (1 open)"); a broker opening his email wants a sentence about him, and a
    /// rule that no longer exists - "No team owns it, so it goes to the admin" - must never be what he is shown.
    /// </summary>
    public static string For(string? reason)
    {
        var text = (reason ?? string.Empty).Trim();
        if (text.Length == 0) return "The enquiry came to you from the workspace rotation.";

        if (text.StartsWith("Owner of the project", StringComparison.OrdinalIgnoreCase))
            return "You run the development this enquiry is about.";
        if (text.StartsWith("Advisor on the property", StringComparison.OrdinalIgnoreCase))
            return "You are the advisor on this property.";
        if (text.Contains("Manager of the team", StringComparison.OrdinalIgnoreCase))
            return "You manage the team that works this development.";
        if (text.Contains("no broker free", StringComparison.OrdinalIgnoreCase))
            return "No broker was free, so as the manager on duty it came to you.";
        if (text.Contains("across the workspace", StringComparison.OrdinalIgnoreCase))
            return "You have the fewest open enquiries in the workspace.";
        if (text.Contains("No salesperson is available", StringComparison.OrdinalIgnoreCase))
            return "Nobody else was free to take it, so it came to you.";
        if (text.Contains("waiting for the admin", StringComparison.OrdinalIgnoreCase))
            return "It is waiting to be handed to someone.";
        if (text.Contains("No team member available", StringComparison.OrdinalIgnoreCase))
            return "It came to you because nobody else was available.";
        if (text.StartsWith("First in the rotation", StringComparison.OrdinalIgnoreCase))
            return "It is your turn in the rotation.";

        // A reason this build does not know: say the neutral truth rather than print an internal rule at a broker.
        return "It came to you from the workspace rotation.";
    }
}
