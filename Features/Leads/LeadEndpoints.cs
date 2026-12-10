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
    int FollowUpCount, bool IsOverdue, System.Text.Json.JsonElement? AssistantContext);

public sealed record LeadStatusRequest(string Status);
public sealed record LeadVipRequest(bool IsVip);
public sealed record AssignLeadRequest(Guid OwnerId);
public sealed record NextStepRequest(string NextStep, DateTimeOffset? DueAt);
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
            db.Leads.Add(lead);

            var owner = await routing.AssignAsync(lead, ct);
            await db.SaveChangesAsync(ct);

            if (owner is not null)
            {
                var propertyTitle = request.PropertyId is null ? null :
                    await db.Properties.Where(p => p.Id == request.PropertyId).Select(p => p.Title).FirstOrDefaultAsync(ct);
                await routing.NotifyOwnerAsync(lead, owner, propertyTitle, "Enhance", ct);
            }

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
        .RequireRateLimiting("leads");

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
            var mapped = items.Select(l => new LeadDto(l.Id, l.Name, l.Email, l.Phone, l.Message,
                l.Status.ToString().ToLowerInvariant(), l.IsVip, l.Source, l.PropertyId, l.Property?.Title, l.CreatedAt,
                l.OwnerId, l.Owner?.FullName, l.NextStep, l.NextStepDueAt, l.RoutingReason, l.FollowUpCount,
                l.NextStepDueAt is not null && l.NextStepDueAt <= now && l.Status != LeadStatus.Closed && l.Status != LeadStatus.Spam,
                ParseContext(l.AssistantContextJson))).ToList();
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
                return ApiResults.BadRequest($"Unknown status '{request.Status}'.");
            lead.Status = parsed;
            if (parsed == LeadStatus.Contacted && lead.ContactedAt is null) lead.ContactedAt = DateTimeOffset.UtcNow;
            if (parsed == LeadStatus.Closed) lead.ClosedAt = DateTimeOffset.UtcNow;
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
            var owner = await db.Users.FirstOrDefaultAsync(u => u.Id == request.OwnerId, ct);
            if (owner is null) return ApiResults.NotFound("That person is not in this workspace.");
            // Handing work out is inside the team: a manager cannot pass an enquiry to another team's desk, and
            // cannot reach for one that belongs to another team in the first place.
            if (!access.CoversPerson(owner.Id))
                return ApiResults.Forbidden("That person is not on your team.");

            lead.OwnerId = owner.Id;
            lead.AssignedAt = DateTimeOffset.UtcNow;
            lead.RoutingReason = "Reassigned by hand";
            lead.NextStep ??= "Call the customer and confirm what they are looking for.";
            lead.NextStepDueAt ??= DateTimeOffset.UtcNow.AddDays(1);
            await db.SaveChangesAsync(ct);
            await routing.NotifyOwnerAsync(lead, owner, lead.Property?.Title, "Enhance", ct);
            return Results.NoContent();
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
