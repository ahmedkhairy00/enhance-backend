using System.Text.Json;
using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Enhance.Api.Features.Permissions;
using Enhance.Api.Features.Teams;
using Enhance.Api.Infrastructure.Leads;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace Enhance.Api.Features.Leads;

public sealed record LeadRequest(string Name, string Email, string? Phone, string? Message, Guid? PropertyId, string? Source, string? Company,
    Guid? ProjectId = null, AssistantContextRequest? AssistantContext = null);

/// <summary>What the site assistant gathered. Stored with the lead so the advisor opens a conversation, not a name.</summary>
public sealed record AssistantContextRequest(decimal? Budget, string? Currency, string? Location, int? Beds, string? Readiness,
    string? PreferredPropertyTitle, string[]? Transcript);

public sealed record LeadDto(Guid Id, string Name, string Email, string? Phone, string? Message, string Status, bool IsVip,
    string? Source, Guid? PropertyId, string? PropertyTitle, DateTimeOffset CreatedAt,
    Guid? OwnerId, string? OwnerName, string? NextStep, DateTimeOffset? NextStepDueAt, string? RoutingReason,
    int FollowUpCount, bool IsOverdue, System.Text.Json.JsonElement? AssistantContext,
    DateTimeOffset? AssignedAt = null, string? LastMovedByName = null, string? PreviousOwnerName = null);

public sealed record LeadStatusRequest(string Status);
public sealed record LeadVipRequest(bool IsVip);

/// <summary>
/// Handing an enquiry to somebody, or putting it back in the pool when <paramref name="OwnerId"/> is null.
///
/// <para><paramref name="SawOwnerId"/> is the owner the screen was showing when the person chose. It is a string on
/// purpose: "" means "the board said nobody owns it", an id means "the board said this person does", and null means
/// the caller did not say - an older screen - so the move is taken at face value. Without it, two people handing the
/// same enquiry out at once both succeed and the second silently overwrites the first.</para>
/// </summary>
public sealed record AssignLeadRequest(Guid? OwnerId, string? SawOwnerId = null);
public sealed record NextStepRequest(string NextStep, DateTimeOffset? DueAt);

/// <summary>One person an enquiry can be handed to, and how much they are already carrying.</summary>
public sealed record AssignablePersonDto(Guid Id, string Name, string Email, string Role, int OpenEnquiries);
public sealed record RoutingRowDto(Guid OwnerId, string Name, string Email, int OpenLeads, int Overdue, int ClosedThisMonth, DateTimeOffset? LastAssignedAt);
public sealed record RoutingDto(int Unassigned, int Overdue, IReadOnlyList<RoutingRowDto> Team);

public static class LeadEndpoints
{
    private static readonly JsonSerializerOptions ContextJson = new(JsonSerializerDefaults.Web);

    private static System.Text.Json.JsonElement? ParseContext(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { using var doc = System.Text.Json.JsonDocument.Parse(json); return doc.RootElement.Clone(); }
        catch { return null; }
    }

    private static bool IsManager(ClaimsPrincipal principal) =>
        principal.IsInRole("Admin") || principal.IsInRole("Manager");

    private static Guid CurrentUserId(ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;

    private static string CurrentUserName(ClaimsPrincipal principal) =>
        principal.FindFirstValue(ClaimTypes.Name) ?? string.Empty;

    /// <summary>
    /// The roles that can hold an enquiry. An editor writes the site and reads no enquiry, so handing one to an editor
    /// would create a record nobody can open: the picker offers these three and the API accepts the same three.
    /// </summary>
    private static readonly string[] EnquiryRoles = ["Sales", "Manager", "Admin"];

    /// <summary>
    /// The people an enquiry may be handed to: everyone in the caller's reach who works enquiries, busiest last. This
    /// is the list the console's picker draws, and it is deliberately the same question the assign endpoint asks, so
    /// the screen cannot offer a person the server will refuse, or hide one it would accept.
    /// </summary>
    private static async Task<List<AssignablePersonDto>> AssignableAsync(AppDbContext db, TeamAccess access, CancellationToken ct)
    {
        var people = await (
            from userRole in db.UserRoles
            join role in db.Roles on userRole.RoleId equals role.Id
            where EnquiryRoles.Contains(role.Name!)
            select new { userRole.UserId, Role = role.Name! }).ToListAsync(ct);

        var rolesById = people
            .GroupBy(row => row.UserId)
            .ToDictionary(group => group.Key, group => RankedRole(group.Select(row => row.Role)));

        var ids = rolesById.Keys.ToList();
        var users = await db.Users.AsNoTracking()
            .Where(user => user.IsActive && ids.Contains(user.Id))
            .ToListAsync(ct);

        var open = await db.Leads.AsNoTracking()
            .Where(lead => lead.OwnerId != null && lead.Status != LeadStatus.Closed && lead.Status != LeadStatus.Spam)
            .GroupBy(lead => lead.OwnerId!.Value)
            .Select(group => new { OwnerId = group.Key, Count = group.Count() })
            .ToListAsync(ct);

        return users
            .Where(user => access.CoversPerson(user.Id))
            .Select(user => new AssignablePersonDto(user.Id, user.FullName, user.Email ?? string.Empty,
                rolesById[user.Id], open.FirstOrDefault(row => row.OwnerId == user.Id)?.Count ?? 0))
            .OrderBy(row => row.OpenEnquiries)
            .ThenBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>The strongest of a person's roles for the purpose of taking an enquiry, so a manager reads as one.</summary>
    private static string RankedRole(IEnumerable<string> roles)
    {
        var held = roles.ToList();
        foreach (var role in new[] { "Admin", "Manager", "Sales" })
            if (held.Contains(role, StringComparer.OrdinalIgnoreCase)) return role;
        return held.FirstOrDefault() ?? string.Empty;
    }

    private static async Task<bool> CanTakeEnquiriesAsync(AppDbContext db, Guid userId, CancellationToken ct) =>
        await (
            from userRole in db.UserRoles
            join role in db.Roles on userRole.RoleId equals role.Id
            where userRole.UserId == userId && EnquiryRoles.Contains(role.Name!)
            select role.Id).AnyAsync(ct);

    /// <summary>
    /// An enquiry carries a visitor's name, phone, email and the assistant transcript. A salesperson or an editor
    /// works the enquiries that are theirs and cannot read or move anybody else's, including an unassigned one,
    /// which belongs to whoever can assign it.
    ///
    /// <para>A manager works their team's enquiries, and the ones nobody owns yet on the units their team works -
    /// the same rule the team calendar and the viewings list ask, from the same resolver.</para>
    /// </summary>
    private static bool MayWork(TeamAccess access, Lead lead) =>
        access.CoversOwner(lead.OwnerId) ||
        (lead.OwnerId is null &&
         (access.CoversUnassigned(lead.Property?.AgentId) || access.CoversUnassigned(lead.Project?.OwnerId)));

    public static IEndpointRouteBuilder MapLeadEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/leads", async (LeadRequest request, AppDbContext db, LeadRoutingService routing, CancellationToken ct) =>
        {
            var errors = new FieldErrors()
                .Length("name", request.Name, RuleSet.NameMin, RuleSet.NameMax)
                .Email("email", request.Email)
                .Phone("phone", request.Phone)
                .Custom("message", request.Message is { Length: > RuleSet.MessageMax }, $"message must be at most {RuleSet.MessageMax} characters.")
                .Custom("source", request.Source is { Length: > 60 }, "source must be at most 60 characters.")
                .Custom("assistantContext.budget", request.AssistantContext?.Budget is { } b && (b < RuleSet.BudgetMin || b > RuleSet.BudgetMax),
                    $"assistantContext.budget must be between {RuleSet.BudgetMin} and {RuleSet.BudgetMax}.")
                .Custom("assistantContext.transcript", request.AssistantContext?.Transcript is { Length: > 200 }, "assistantContext.transcript must be at most 200 lines.")
                .Custom("assistantContext.transcript", request.AssistantContext?.Transcript?.Any(l => l.Length > 2000) == true, "each transcript line must be at most 2000 characters.");
            if (errors.Any) return errors.Problem();
            if (!string.IsNullOrWhiteSpace(request.Company)) return Results.Ok(new { id = Guid.Empty, status = "ignored" });

            if (request.PropertyId is not null && !await db.Properties.AnyAsync(p => p.Id == request.PropertyId, ct))
                return ApiResults.NotFound("Property not found.");
            if (request.ProjectId is not null && !await db.Projects.AnyAsync(p => p.Id == request.ProjectId, ct))
                return new FieldErrors().Custom("projectId", true, "projectId must be an existing project.").Problem();

            var lead = new Lead
            {
                Name = request.Name.Trim(),
                Email = request.Email.Trim().ToLowerInvariant(),
                Phone = request.Phone?.Trim(),
                Message = request.Message?.Trim(),
                Source = string.IsNullOrWhiteSpace(request.Source) ? "website" : request.Source.Trim(),
                PropertyId = request.PropertyId,
                ProjectId = request.ProjectId,
                AssistantContextJson = request.AssistantContext is null
                    ? null
                    : JsonSerializer.Serialize(request.AssistantContext, ContextJson)
            };
            // Two presses of one button are one enquiry. A visitor who taps Send twice, or whose connection retries,
            // must not fill the board with the same person twice: an identical submission inside a minute is the same
            // enquiry, and the answer is the row that already exists. Nothing is lost, because the second press asked
            // for exactly what the first one did.
            var justNow = DateTimeOffset.UtcNow.AddMinutes(-1);
            var already = await db.Leads.AsNoTracking()
                .Where(existing => existing.Email == lead.Email
                                   && existing.PropertyId == lead.PropertyId
                                   && existing.ProjectId == lead.ProjectId
                                   // A message is optional, and SQL never matches NULL to NULL: an enquiry with no
                                   // message would never be seen as the same one twice.
                                   && (existing.Message == lead.Message ||
                                       (existing.Message == null && lead.Message == null))
                                   && existing.CreatedAt >= justNow)
                .OrderByDescending(existing => existing.CreatedAt)
                .FirstOrDefaultAsync(ct);
            if (already is not null)
            {
                var alreadyOwner = already.OwnerId is null ? null :
                    await db.Users.AsNoTracking().Where(u => u.Id == already.OwnerId)
                        .Select(u => u.FullName).FirstOrDefaultAsync(ct);
                return Results.Ok(new
                {
                    already.Id,
                    status = already.Status.ToString().ToLowerInvariant(),
                    owner = alreadyOwner,
                    nextStep = already.NextStep,
                    nextStepDueAt = already.NextStepDueAt,
                    duplicate = true
                });
            }

            db.Leads.Add(lead);

            var owner = await routing.AssignAsync(lead, ct);
            await db.SaveChangesAsync(ct);

            // How the enquiry reached its first desk, written down like every later move, so the board can answer
            // "who put it here" for the routing rule as well as for a person.
            db.LeadAssignments.Add(new LeadAssignment
            {
                LeadId = lead.Id,
                FromOwnerId = null,
                ToOwnerId = lead.OwnerId,
                ByUserId = null,
                // No name: the routing rule is not a person, and "The routing rule" printed in an Arabic console is
                // an internal phrase in the wrong language. The row still records the move - by nobody, at that time.
                ByUserName = string.Empty,
                At = lead.AssignedAt ?? DateTimeOffset.UtcNow,
                Reason = lead.RoutingReason ?? string.Empty
            });
            await db.SaveChangesAsync(ct);

            var propertyTitle = request.PropertyId is null ? null :
                await db.Properties.Where(p => p.Id == request.PropertyId).Select(p => p.Title).FirstOrDefaultAsync(ct);
            // Three audiences, each told once: the person who has it, the workspace's admin, and the manager of the
            // team it landed on. Each call returns the addresses it actually reached, so the next one can skip them
            // and a manager who is also the owner - or the admin - gets one message, not three.
            var told = new List<string>();
            if (owner is not null)
                told.AddRange(await routing.NotifyOwnerAsync(lead, owner, propertyTitle, "Enhance", ct));
            told.AddRange(await routing.NotifyAdminAsync(lead, owner, propertyTitle, "Enhance", ct));
            await routing.NotifyTeamAsync(lead, owner, propertyTitle, "Enhance", told, ct);

            return Results.Created($"/api/admin/leads/{lead.Id}", new
            {
                lead.Id,
                status = lead.Status.ToString().ToLowerInvariant(),
                owner = owner?.FullName,
                nextStep = lead.NextStep,
                nextStepDueAt = lead.NextStepDueAt
            });
        })
        .WithTags("Leads")
        .WithName("CreateLead")
        .AllowAnonymous()
        .RequireRateLimiting("publicWrites");

        // An editor writes the site, not a customer's enquiry. The switch is what the console's navigation reads, so
        // the block is hidden for a role that holds nothing here rather than opening on an empty board.
        var admin = app.MapGroup("/admin/leads").WithTags("Admin: Leads").RequireAuthorization("Staff")
            .RequireComponent(ComponentRegistry.AdminLeads);

        admin.MapGet("/", async (AppDbContext db, ClaimsPrincipal principal, CancellationToken ct, string? status = null, int page = 1, int pageSize = 25) =>
        {
            var query = db.Leads.AsNoTracking().Include(l => l.Property).Include(l => l.Owner).AsQueryable();

            // A salesperson sees the enquiries they own, a manager their team's, an admin the whole board. An
            // unassigned enquiry is nobody's yet, and it carries a visitor's name, phone, email and the assistant
            // transcript: it stays with the people who can assign it, which is what the viewing list already does.
            var access = await TeamScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();
            if (!access.SeesAll)
            {
                var people = access.VisibleUserIds;
                var units = access.ManagedMemberIds;
                query = query.Where(l =>
                    (l.OwnerId != null && people.Contains(l.OwnerId.Value))
                    || (l.OwnerId == null &&
                        ((l.Property != null && l.Property.AgentId != null && units.Contains(l.Property.AgentId.Value))
                         || (l.Project != null && l.Project.OwnerId != null &&
                             units.Contains(l.Project.OwnerId.Value)))));
            }
            if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<LeadStatus>(status, true, out var parsed))
                query = query.Where(l => l.Status == parsed);

            var (currentPage, size, skip) = Paging.Normalize(page, pageSize);
            var total = await query.CountAsync(ct);
            var items = await query.OrderByDescending(l => l.CreatedAt).Skip(skip).Take(size).ToListAsync(ct);
            var now = DateTimeOffset.UtcNow;
            // Who last put each enquiry where it is, for the rows on this page only. One query for the page rather
            // than one per row, and grouped here rather than in SQL: a grouped "latest per lead" is a different
            // shape on every provider.
            var pageIds = items.Select(l => l.Id).ToList();
            var moves = await db.LeadAssignments.AsNoTracking()
                .Where(move => pageIds.Contains(move.LeadId))
                .OrderByDescending(move => move.At)
                .Select(move => new { move.LeadId, move.FromOwnerId, move.ToOwnerId, move.FromOwnerName, move.ByUserName, move.At })
                .ToListAsync(ct);
            var lastMove = moves.GroupBy(move => move.LeadId)
                .ToDictionary(group => group.Key, group => group.First());

            // Who held it before the move that put it where it is. The console promised an admin that switching a
            // person off keeps their name on the enquiries they touched, so a handover has to leave it readable on
            // the row. A move from somebody back to themselves is not a change of hands and prints nothing.
            string? PreviousOwner(Lead lead) =>
                lastMove.TryGetValue(lead.Id, out var move)
                && move.FromOwnerId is { } from
                && from != move.ToOwnerId
                && !string.IsNullOrWhiteSpace(move.FromOwnerName)
                    ? move.FromOwnerName
                    : null;

            var mapped = items.Select(l => new LeadDto(l.Id, l.Name, l.Email, l.Phone, l.Message,
                l.Status.ToString().ToLowerInvariant(), l.IsVip, l.Source, l.PropertyId, l.Property?.Title, l.CreatedAt,
                l.OwnerId, l.Owner?.FullName, l.NextStep, l.NextStepDueAt, l.RoutingReason, l.FollowUpCount,
                l.NextStepDueAt is not null && l.NextStepDueAt <= now && l.Status != LeadStatus.Closed && l.Status != LeadStatus.Spam,
                ParseContext(l.AssistantContextJson), l.AssignedAt,
                lastMove.TryGetValue(l.Id, out var move) ? move.ByUserName : null, PreviousOwner(l))).ToList();
            return Results.Ok(new PagedResult<LeadDto>(mapped, currentPage, size, total));
        });

        admin.MapPatch("/{id:guid}/status", async (Guid id, LeadStatusRequest request, AppDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
        {
            var access = await TeamScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();
            var lead = await db.Leads.Include(l => l.Property).Include(l => l.Project)
                .FirstOrDefaultAsync(l => l.Id == id, ct);
            if (lead is null || !MayWork(access, lead)) return ApiResults.NotFound("Lead not found.");
            if (!Enum.TryParse<LeadStatus>(request.Status, true, out var parsed))
                return new FieldErrors().Custom("status", true, $"Unknown status '{request.Status}'.")
                    .Code("status", "lead.status_unknown").Problem();
            lead.Status = parsed;
            if (parsed == LeadStatus.Contacted && lead.ContactedAt is null) lead.ContactedAt = DateTimeOffset.UtcNow;
            // Closing stamps the date the work ended, and reopening takes it back: a row that reads "Contacted" while
            // still carrying a closed date is a row whose closed figure counts work that is open again.
            if (parsed == LeadStatus.Closed) lead.ClosedAt = DateTimeOffset.UtcNow;
            else if (lead.ClosedAt is not null) lead.ClosedAt = null;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        // The VIP mark is the admin's own judgement about a person, so it is set here and read back on the row.
        admin.MapPatch("/{id:guid}/vip", async (Guid id, LeadVipRequest request, AppDbContext db, CancellationToken ct) =>
        {
            var lead = await db.Leads.FirstOrDefaultAsync(l => l.Id == id, ct);
            if (lead is null) return ApiResults.NotFound("Lead not found.");
            lead.IsVip = request.IsVip;
            lead.VipSince = request.IsVip ? (lead.VipSince ?? DateTimeOffset.UtcNow) : null;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        })
        .WithName("SetLeadVip");

        // Who this person may hand an enquiry to. The picker used to read the routing board, which only carries
        // people in the Sales and Manager roles, so a workspace whose only staff account was its admin was offered a
        // dropdown with nothing in it but the name already on the row. This answers the question the picker asks.
        admin.MapGet("/assignable", async (AppDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
        {
            var access = await TeamScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();
            return Results.Ok(new { people = await AssignableAsync(db, access, ct) });
        })
        .WithName("GetAssignablePeople");

        admin.MapGet("/routing", async (AppDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
        {
            // The board a manager hands work out from is their own team's: the rows are the people they may assign
            // to, and the counters are that team's work. The admin's board is the whole workspace.
            var access = await TeamScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();

            var now = DateTimeOffset.UtcNow;
            var leads = await db.Leads.AsNoTracking().Include(l => l.Owner).Include(l => l.Property).Include(l => l.Project)
                .ToListAsync(ct);
            var users = await db.Users.AsNoTracking().ToListAsync(ct);
            var salesIds = await (
                from userRole in db.UserRoles
                join role in db.Roles on userRole.RoleId equals role.Id
                where role.Name == "Sales" || role.Name == "Manager"
                select userRole.UserId).ToListAsync(ct);

            bool OnTheBoard(Lead lead) =>
                access.CoversOwner(lead.OwnerId) ||
                (lead.OwnerId is null && (access.CoversUnassigned(lead.Property?.AgentId) ||
                                          access.CoversUnassigned(lead.Project?.OwnerId)));

            var mine = leads.Where(OnTheBoard).ToList();

            var team = users.Where(u => salesIds.Contains(u.Id) && access.CoversPerson(u.Id)).Select(u =>
            {
                var theirs = mine.Where(l => l.OwnerId == u.Id).ToList();
                var open = theirs.Where(l => l.Status != LeadStatus.Closed && l.Status != LeadStatus.Spam).ToList();
                return new RoutingRowDto(u.Id, u.FullName, u.Email ?? string.Empty, open.Count,
                    open.Count(l => l.NextStepDueAt is not null && l.NextStepDueAt <= now),
                    theirs.Count(l => l.Status == LeadStatus.Closed && l.ClosedAt >= now.AddDays(-30)),
                    theirs.OrderByDescending(l => l.AssignedAt).Select(l => l.AssignedAt).FirstOrDefault());
            }).OrderByDescending(r => r.OpenLeads).ToList();

            return Results.Ok(new RoutingDto(
                mine.Count(l => l.OwnerId == null),
                mine.Count(l => l.OwnerId != null && l.NextStepDueAt != null && l.NextStepDueAt <= now &&
                                l.Status != LeadStatus.Closed && l.Status != LeadStatus.Spam),
                team));
        })
        .WithName("GetLeadRouting");

        admin.MapPut("/{id:guid}/owner", async (Guid id, AssignLeadRequest request, AppDbContext db, ClaimsPrincipal principal,
            LeadRoutingService routing, CancellationToken ct) =>
        {
            // Handing an enquiry to a person is the manager's move. If a salesperson could do it they could assign
            // themselves any enquiry in the workspace, which is the scoping above undone in one request.
            if (!IsManager(principal)) return ApiResults.Forbidden("Only an admin or a manager can assign an enquiry.");
            var access = await TeamScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();
            var lead = await db.Leads.Include(l => l.Property).Include(l => l.Project)
                .FirstOrDefaultAsync(l => l.Id == id, ct);
            if (lead is null || !MayWork(access, lead)) return ApiResults.NotFound("Lead not found.");

            // Two people handing the same enquiry out at once. The second one is answering a board that has already
            // moved, so it is refused by name instead of quietly overwriting the first move: an enquiry that changes
            // hands twice in a second and only records the last one is how it ends up on a desk nobody chose.
            if (request.SawOwnerId is not null)
            {
                Guid? saw = Guid.TryParse(request.SawOwnerId, out var parsed) ? parsed : null;
                if (saw != lead.OwnerId)
                    return ApiResults.Coded(StatusCodes.Status409Conflict, "Conflict",
                        "Somebody else moved this enquiry while you were looking at it. Reload the board to see who has it now.",
                        "lead.moved_on");
            }

            AppUser? owner = null;
            if (request.OwnerId is { } ownerId)
            {
                owner = await db.Users.FirstOrDefaultAsync(u => u.Id == ownerId, ct);
                if (owner is null) return ApiResults.NotFound("That person is not in this workspace.");
                // Handing work out is inside the team: a manager cannot pass an enquiry to another team's desk, and
                // cannot reach for one that belongs to another team in the first place.
                if (!access.CoversPerson(owner.Id))
                    return ApiResults.Forbidden("That person is not on your team.");
                if (!await CanTakeEnquiriesAsync(db, owner.Id, ct))
                    return ApiResults.Coded(StatusCodes.Status400BadRequest, "Bad request",
                        $"{owner.FullName} does not work enquiries. Give them the Sales or Manager role, or hand it to somebody who has one.",
                        "lead.not_an_enquiry_role", new Dictionary<string, object?> { ["person"] = owner.FullName });
            }

            var fromOwnerId = lead.OwnerId;
            // Named now, while the row is still there to read: the point of the line is that the enquiry keeps saying
            // who held it before, after that person has left the board or been switched off.
            var fromOwnerName = fromOwnerId is { } previousOwner
                ? await db.Users.AsNoTracking().Where(u => u.Id == previousOwner)
                    .Select(u => u.FullName).FirstOrDefaultAsync(ct)
                : null;
            var byName = CurrentUserName(principal);
            lead.OwnerId = request.OwnerId;
            lead.AssignedAt = DateTimeOffset.UtcNow;
            lead.RoutingReason = request.OwnerId is null ? "Unowned: waiting for the admin to assign" : "Reassigned by hand";
            lead.NextStep ??= "Call the customer and confirm what they are looking for.";
            lead.NextStepDueAt ??= DateTimeOffset.UtcNow.AddDays(1);

            db.LeadAssignments.Add(new LeadAssignment
            {
                LeadId = lead.Id,
                FromOwnerId = fromOwnerId,
                FromOwnerName = fromOwnerName,
                ToOwnerId = lead.OwnerId,
                ByUserId = CurrentUserId(principal),
                ByUserName = byName,
                At = lead.AssignedAt.Value,
                Reason = lead.RoutingReason
            });
            await db.SaveChangesAsync(ct);

            // Handing an enquiry to somebody moves it onto a team, so that team's manager hears about it too - unless
            // he is the person it was handed to, in which case he already has the copy above.
            var told = new List<string>();
            if (owner is not null)
                told.AddRange(await routing.NotifyOwnerAsync(lead, owner, lead.Property?.Title, "Enhance", ct));
            await routing.NotifyTeamAsync(lead, owner, lead.Property?.Title, "Enhance", told, ct);

            // The row answers with what it now holds, so the screen shows the move it just made instead of repeating
            // what it hoped happened.
            return Results.Ok(new
            {
                lead.Id,
                ownerId = lead.OwnerId,
                ownerName = owner?.FullName,
                assignedAt = lead.AssignedAt,
                movedBy = byName,
                // A move from somebody back to themselves is not a change of hands, and the row does not print it.
                previousOwnerName = fromOwnerId is { } previous && previous != lead.OwnerId ? fromOwnerName : null
            });
        })
        .WithName("AssignLead");

        admin.MapPut("/{id:guid}/next-step", async (Guid id, NextStepRequest request, AppDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
        {
            var access = await TeamScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();
            var lead = await db.Leads.Include(l => l.Property).Include(l => l.Project)
                .FirstOrDefaultAsync(l => l.Id == id, ct);
            if (lead is null || !MayWork(access, lead)) return ApiResults.NotFound("Lead not found.");
            lead.NextStep = request.NextStep?.Trim();
            lead.NextStepDueAt = request.DueAt;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        })
        .WithName("SetLeadNextStep");

        return app;
    }
}
