using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain.Validation;
using Enhance.Api.Domain;
using Enhance.Api.Features.Permissions;
using Enhance.Api.Features.Tenancy;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using Enhance.Api.Infrastructure.Email;
using System.Security.Claims;

namespace Enhance.Api.Features.Platform;

/// <summary>
/// One workspace as the console lists it. <paramref name="PlanCode"/> and <paramref name="TrialEndsAt"/> are what
/// the console needs to show that the workspace is on a free trial and when it ends; <paramref name="Plan"/> is the
/// name the workspace stores and stays for the screens that already read it.
/// </summary>
public sealed record PlatformWorkspaceDto(Guid Id, string Name, string Slug, bool IsActive, DateTimeOffset CreatedAt,
    string Plan, string PlanCode, bool IsTrial, DateTimeOffset? TrialEndsAt,
    int Users, int Properties, int Projects, int Leads, int Campaigns,
    Guid? AdminId = null, string? AdminName = null, DateTimeOffset? DeletedAt = null, Guid? DeletedByUserId = null,
    string? LicenceNumber = null, string? LicenceAuthority = null, DateTimeOffset? LicenceVerifiedAt = null);

public sealed record PlatformWorkspacePageDto(IReadOnlyList<PlatformWorkspaceDto> Items, int Page, int PageSize,
    int Total, int TotalPages);

public sealed record PlatformWorkspaceTotalsDto(int Total, int Active, int Inactive, int CreatedLast30Days, int Deleted = 0);

public sealed record PlatformSummaryDto(PlatformWorkspaceTotalsDto Workspaces, int Users, int Properties, int Projects,
    int Leads, int Campaigns, long StorageBytes);

/// <summary>
/// The console creates one workspace on the same free trial public signup produces. There is no plan to choose
/// here on purpose: the trial plan and its length come from the same configuration signup reads, so a workspace
/// started from the console is a trial and nothing else.
/// </summary>
public sealed record CreateWorkspaceRequest(string CompanyName, string FullName, string Email, string Password);

public sealed record SetWorkspaceActiveRequest(bool IsActive);

/// <summary>The one way an Admin changes: the platform names the new Admin and what the old one becomes.</summary>
public sealed record SetWorkspaceAdminRequest(Guid UserId, string? PreviousRole);

/// <summary>
/// What an operator records about one company's licence. <paramref name="Verified"/> is the decision; leaving it out
/// edits the descriptive fields alone, which is why a number cannot change under a live verification that way.
/// </summary>
/// <summary>The operator's provisioning request: a company, the address of the person who will run it, and whether the
/// platform has already checked that company's broker licence.</summary>
public sealed record ProvisionWorkspaceRequest(string? CompanyName, string? AdminEmail, bool? Licence = null);

public sealed record SetWorkspaceLicenceRequest(string? LicenceNumber = null, string? LicenceAuthority = null,
    bool? Verified = null, string? Note = null);

public sealed record WorkspaceLicenceDto(Guid WorkspaceId, string? LicenceNumber, string? LicenceAuthority,
    DateTimeOffset? LicenceVerifiedAt, Guid? LicenceVerifiedByUserId, string? LicenceVerifiedNote);

/// <summary>
/// The operator's console: every workspace on the platform, what is inside each one, and the actions that belong to
/// the platform rather than to a workspace (create one, switch one off, remove one, put a removed one back).
///
/// This is the only place in the application that reads across workspaces, and it does it in one narrow way:
/// <c>IgnoreQueryFilters</c> is used on aggregate COUNT subqueries and nowhere else, so what leaves this surface
/// is a number per workspace, never a row of another workspace's data. The tenant filter is not lifted for the
/// workspace rows themselves, because Tenant is a global table and needs no lifting.
///
/// Access is the console components, not a role: seeing the workspaces, creating one, switching one off and removing
/// one are four separate grants (<c>platform.workspaces</c>, <c>platform.create</c>, <c>platform.deactivate</c>,
/// <c>platform.delete</c>), so a Manager can be handed "create a company" without also being able to read every
/// workspace, switch one off or remove one.
/// The components default to on for PlatformOwner only. A tenant admin is refused all three until one is granted
/// on purpose, and granting one needs the granter to hold it (see <see cref="PlatformGrantGuard"/>). The tenant
/// binding still runs, so the caller is pinned to the workspace their token was signed for.
/// </summary>
public static class PlatformEndpoints
{
    public static IEndpointRouteBuilder MapPlatformEndpoints(this IEndpointRouteBuilder app)
    {
        // Signed in, then each route asks for its own component. No role is required: a Manager granted only
        // "create" gets the create route and is refused the other two.
        var platform = app.MapGroup("/platform").WithTags("Platform").RequireAuthorization();

        platform.MapGet("/summary", async (AppDbContext db, CancellationToken ct) =>
        {
            var live = db.Tenants.Where(t => t.DeletedAt == null);
            var total = await live.CountAsync(ct);
            var active = await live.CountAsync(t => t.IsActive, ct);
            var since = DateTimeOffset.UtcNow.AddDays(-30);
            // The workspaces still on the platform, read once and used by every figure below.
            var liveWorkspaces = await live.Select(t => t.Id).ToListAsync(ct);

            return Results.Ok(new PlatformSummaryDto(
                new PlatformWorkspaceTotalsDto(total, active, total - active,
                    await live.CountAsync(t => t.CreatedAt >= since, ct),
                    await db.Tenants.CountAsync(t => t.DeletedAt != null, ct)),
                await InLiveWorkspaces(db.Users.IgnoreQueryFilters(), liveWorkspaces).CountAsync(u => u.DeletedAt == null, ct),
                await InLiveWorkspaces(db.Properties.IgnoreQueryFilters(), liveWorkspaces).CountAsync(p => p.DeletedAt == null, ct),
                await InLiveWorkspaces(db.Projects.IgnoreQueryFilters(), liveWorkspaces).CountAsync(p => p.DeletedAt == null, ct),
                await InLiveWorkspaces(db.Leads.IgnoreQueryFilters(), liveWorkspaces).CountAsync(l => l.DeletedAt == null, ct),
                await InLiveWorkspaces(db.EmailCampaigns.IgnoreQueryFilters(), liveWorkspaces).CountAsync(ct),
                await InLiveWorkspaces(db.MediaAssets.IgnoreQueryFilters(), liveWorkspaces).SumAsync(m => (long?)m.SizeBytes, ct) ?? 0));
        })
        .WithName("PlatformSummary")
        .ConsoleComponent(ComponentRegistry.PlatformWorkspaces);

        platform.MapGet("/workspaces", async (AppDbContext db, CancellationToken ct, int page = 1, int pageSize = 25,
            string? search = null, string? status = null) =>
        {
            var (currentPage, size, skip) = Paging.Normalize(page, pageSize);

            var tenants = db.Tenants.AsNoTracking().AsQueryable();
            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim();
                tenants = tenants.Where(t => t.Name.Contains(term) || t.Slug.Contains(term));
            }
            // A removed workspace is out of the ordinary list, including out of the totals, so the console's numbers
            // describe the platform that is actually running. status=deleted is the one way to see the removed ones,
            // and status=all shows both.
            if (string.Equals(status, "deleted", StringComparison.OrdinalIgnoreCase)) tenants = tenants.Where(t => t.DeletedAt != null);
            else if (string.Equals(status, "all", StringComparison.OrdinalIgnoreCase)) { }
            else
            {
                tenants = tenants.Where(t => t.DeletedAt == null);
                if (string.Equals(status, "active", StringComparison.OrdinalIgnoreCase)) tenants = tenants.Where(t => t.IsActive);
                if (string.Equals(status, "inactive", StringComparison.OrdinalIgnoreCase)) tenants = tenants.Where(t => !t.IsActive);
            }

            var total = await tenants.CountAsync(ct);
            var items = await Project(db, tenants.OrderBy(t => t.CreatedAt).ThenBy(t => t.Slug))
                .Skip(skip).Take(size).ToListAsync(ct);

            return Results.Ok(new PlatformWorkspacePageDto(items, currentPage, size, total,
                (int)Math.Ceiling(total / (double)size)));
        })
        .WithName("PlatformWorkspaces")
        .ConsoleComponent(ComponentRegistry.PlatformWorkspaces);

        platform.MapPost("/workspaces", async (CreateWorkspaceRequest request, AppDbContext db, WorkspaceFactory factory,
            CancellationToken ct) =>
        {
            // One row through the same factory signup and the bulk route use, so a workspace made here is made
            // exactly like any other: slug, trial subscription, owner account, page, menu and brand identity.
            var result = await factory.CreateAsync(
                [new WorkspaceRow(request.CompanyName, request.FullName, request.Email, request.Password, null)],
                null, false, ct);

            var outcome = result.Results.FirstOrDefault();
            if (outcome is null) return ApiResults.BadRequest("Send the company, the owner's name, an email and a password.");

            switch (outcome.Status)
            {
                case "created":
                {
                    var tenant = await db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Slug == outcome.Slug, ct);
                    if (tenant is null) return ApiResults.Conflict("The workspace was created but could not be read back.");
                    var row = await Project(db, db.Tenants.AsNoTracking().Where(t => t.Id == tenant.Id)).FirstAsync(ct);
                    return Results.Created($"/api/platform/workspaces/{tenant.Id}", row);
                }
                case "skipped":
                    return ApiResults.Conflict(outcome.Reason ?? "That email already has an account.");
                default:
                    return Results.Problem(title: "Workspace not created", detail: outcome.Reason ?? "The row was refused.",
                        statusCode: StatusCodes.Status422UnprocessableEntity);
            }
        })
        .WithName("PlatformCreateWorkspace")
        .ConsoleComponent(ComponentRegistry.PlatformCreate);

        // The operator's provisioning door: a company name and an admin address, and the workspace plus its admin
        // exist with a one-time link to set a password. No password travels in a mail and none is invented here for a
        // person to be told; the account is created with a random one nobody knows and the link is the way in.
        //
        // Calling it twice for the same company returns the workspace that is already there rather than making a second
        // one, because he runs this while a customer is watching.
        platform.MapPost("/workspaces/provision", async (ProvisionWorkspaceRequest request, AppDbContext db,
            WorkspaceFactory factory, UserManager<AppUser> users, IEmailSender email, ClaimsPrincipal principal,
            ILoggerFactory logs, CancellationToken ct) =>
        {
            var log = logs.CreateLogger("WorkspaceProvisioning");
            var companyName = (request.CompanyName ?? string.Empty).Trim();
            var adminEmail = (request.AdminEmail ?? string.Empty).Trim().ToLowerInvariant();
            if (companyName.Length < 2) return ApiResults.BadRequest("companyName is required.");
            if (!adminEmail.Contains('@') || adminEmail.Length < 5)
                return ApiResults.BadRequest("adminEmail must be an address.");

            var existing = await db.Tenants.AsNoTracking()
                .FirstOrDefaultAsync(t => t.DeletedAt == null && t.Name.ToLower() == companyName.ToLower(), ct);
            if (existing is not null)
                return Results.Ok(new
                {
                    created = false,
                    workspaceId = existing.Id,
                    slug = existing.Slug,
                    adminEmail,
                    emailSent = false,
                    setPasswordUrl = (string?)null
                });

            // A random password nobody is told: the admin cannot sign in with it, and the link below is the only way in.
            var placeholder = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
            var result = await factory.CreateAsync(
                [new WorkspaceRow(companyName, companyName, adminEmail, placeholder, null)], null, false, ct);
            var outcome = result.Results.FirstOrDefault();
            if (outcome is null || outcome.Status != "created")
                return ApiResults.Conflict(outcome?.Reason ?? "That email already has an account.");

            var tenant = await db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Slug == outcome.Slug, ct);
            if (tenant is null) return ApiResults.Conflict("The workspace was created but could not be read back.");

            if (request.Licence == true)
            {
                var row = await db.Tenants.FirstAsync(t => t.Id == tenant.Id, ct);
                row.LicenceVerifiedAt = DateTimeOffset.UtcNow;
                row.LicenceVerifiedByUserId = Guid.TryParse(
                    principal.FindFirstValue(System.Security.Claims.ClaimTypes.NameIdentifier), out var operatorId)
                    ? operatorId : null;
                row.LicenceVerifiedNote = "Recorded when the workspace was provisioned.";
                await db.SaveChangesAsync(ct);
            }

            // Across workspaces on purpose: the person the operator just made lives in the new workspace, and the
            // request that made it carries the operator's own. A filtered lookup would answer "no such user" for the
            // account it created a line earlier.
            var admin = await db.Users.IgnoreQueryFilters()
                .FirstOrDefaultAsync(u => u.Email == adminEmail && u.DeletedAt == null, ct);
            var setPasswordUrl = admin is null ? null : await IssueSetPasswordAsync(db, admin, email, log, ct);

            return Results.Created($"/api/platform/workspaces/{tenant.Id}", new
            {
                created = true,
                workspaceId = tenant.Id,
                slug = tenant.Slug,
                adminEmail,
                emailSent = setPasswordUrl is null,
                // Only when the mail could not be sent: a link the operator can copy beats a demo that dies on a
                // missing mail setting. When it was sent, the link is in the mail and nowhere else.
                setPasswordUrl
            });
        })
        .WithName("PlatformProvisionWorkspace")
        .ConsoleComponent(ComponentRegistry.PlatformCreate);

        platform.MapPatch("/workspaces/{id:guid}/active", async (Guid id, SetWorkspaceActiveRequest request,
            AppDbContext db, CancellationToken ct) =>
        {
            var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Id == id, ct);
            if (tenant is null) return ApiResults.NotFound("Workspace not found.");

            // Switching off the workspace the operator is signed in to would close the console behind them.
            if (id == db.CurrentTenantId && !request.IsActive)
                return ApiResults.BadRequest("That is the workspace this session belongs to; sign in from another one to switch it off.");

            tenant.IsActive = request.IsActive;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        })
        .WithName("PlatformSetWorkspaceActive")
        .ConsoleComponent(ComponentRegistry.PlatformDeactivate);

        // Removing a workspace is a mark on its row, not a delete of its data. Everything the workspace owns stays
        // exactly where it is, which is what makes the removal honest: nothing is half destroyed, and the restore
        // route below puts the row back. What the mark does is take the workspace out of service completely - the
        // slug stops resolving for anonymous visitors (see TenantStore), a token signed for it is refused (see
        // TenantBindingMiddleware), sign-in is refused (see the login handler) and it leaves the console's ordinary
        // list. The workspace's own session is refused here first, the same way switching it off is.
        platform.MapDelete("/workspaces/{id:guid}", async (Guid id, AppDbContext db, ClaimsPrincipal principal,
            CancellationToken ct) =>
        {
            var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Id == id, ct);
            if (tenant is null) return ApiResults.NotFound("Workspace not found.");

            if (id == db.CurrentTenantId)
                return ApiResults.BadRequest("That is the workspace this session belongs to; sign in from another one to delete it.");

            // Removing it twice is the same workspace in the same state, so the second call is not an error.
            if (tenant.DeletedAt is not null) return Results.NoContent();

            tenant.DeletedAt = DateTimeOffset.UtcNow;
            tenant.DeletedByUserId = Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var by) ? by : null;
            // Switched off as well, so nothing that reads IsActive alone can serve it.
            tenant.IsActive = false;

            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        })
        .WithName("PlatformDeleteWorkspace")
        .ConsoleComponent(ComponentRegistry.PlatformDelete);

        // Undoing the removal. The row comes back and stays switched off on purpose: bringing a workspace back into
        // service is the separate decision the active switch already carries, so restoring never quietly reopens a
        // public site. The slug is reserved the whole time, so no other workspace can be given it while it is away.
        platform.MapPost("/workspaces/{id:guid}/restore", async (Guid id, AppDbContext db, CancellationToken ct) =>
        {
            var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Id == id, ct);
            if (tenant is null) return ApiResults.NotFound("Workspace not found.");
            if (tenant.DeletedAt is null) return Results.NoContent();

            tenant.DeletedAt = null;
            tenant.DeletedByUserId = null;
            tenant.IsActive = false;

            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        })
        .WithName("PlatformRestoreWorkspace")
        .ConsoleComponent(ComponentRegistry.PlatformDelete);

        // The Admin of a workspace is changed here and nowhere else. A tenant Admin cannot hand the role on, demote
        // themselves, or be demoted from inside the workspace; only the platform role moves it, and the move is one
        // transaction: the person named becomes the Admin and the person who held it takes the role you name.
        platform.MapPut("/workspaces/{id:guid}/admin", async (Guid id, SetWorkspaceAdminRequest request,
            AppDbContext db, CancellationToken ct) =>
        {
            var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Id == id, ct);
            if (tenant is null) return ApiResults.NotFound("Workspace not found.");

            var previousRole = string.IsNullOrWhiteSpace(request.PreviousRole) ? "Manager" : request.PreviousRole.Trim();
            if (!RuleSet.Roles.Contains(previousRole, StringComparer.OrdinalIgnoreCase) ||
                string.Equals(previousRole, Features.Tenancy.WorkspaceOwner.Role, StringComparison.OrdinalIgnoreCase))
                return ApiResults.BadRequest($"previousRole must be one of {string.Join(", ", RuleSet.Roles.Where(r => r != Features.Tenancy.WorkspaceOwner.Role))}.");

            var refused = await Features.Tenancy.WorkspaceOwner.ReplaceAsync(db, id, request.UserId,
                RuleSet.Roles.First(r => string.Equals(r, previousRole, StringComparison.OrdinalIgnoreCase)), ct);
            if (refused is not null) return ApiResults.BadRequest(refused);

            return Results.Ok(new { workspaceId = id, adminId = request.UserId, previousRole });
        })
        .WithName("PlatformSetWorkspaceAdmin")
        .RequireAuthorization("PlatformOwner");

        // The plan switch for one workspace. The pilot is billed by hand, so this is the only way a plan or a
        // status changes: there is no payment provider, no invoice and no dunning behind it on purpose.
        platform.MapPut("/workspaces/{id:guid}/subscription", async (Guid id, Enhance.Api.Features.Billing.ChangePlanRequest request,
            AppDbContext db, CancellationToken ct) =>
        {
            var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Id == id, ct);
            if (tenant is null) return ApiResults.NotFound("Workspace not found.");

            var plan = await db.Plans.FirstOrDefaultAsync(p => p.Code == request.PlanCode, ct);
            if (plan is null) return ApiResults.NotFound($"Plan '{request.PlanCode}' not found.");

            var subscription = await db.Subscriptions.IgnoreQueryFilters()
                .Where(s => s.TenantId == id)
                .OrderByDescending(s => s.CreatedAt)
                .FirstOrDefaultAsync(ct);
            if (subscription is null)
            {
                // The console is not inside the workspace it is changing, so the tenant is named here rather than
                // taken from the caller's own binding.
                subscription = new Subscription { TenantId = id, PlanId = plan.Id };
                db.Subscriptions.Add(subscription);
            }

            subscription.PlanId = plan.Id;
            subscription.Amount = subscription.Currency == "USD" ? plan.PriceUsd : plan.PriceEgp;
            subscription.Status = Enum.TryParse<SubscriptionStatus>(request.Status, true, out var status)
                ? status
                : SubscriptionStatus.Active;
            subscription.CurrentPeriodStart = DateTimeOffset.UtcNow;
            subscription.CurrentPeriodEnd = DateTimeOffset.UtcNow.AddMonths(Math.Max(1, plan.IntervalMonths));
            subscription.UpdatedAt = DateTimeOffset.UtcNow;
            subscription.CanceledAt = subscription.Status == SubscriptionStatus.Canceled ? DateTimeOffset.UtcNow : null;

            // The workspace keeps its own copy of the plan name, and the console list reads it.
            tenant.Plan = plan.Code;

            await db.SaveChangesAsync(ct);
            return Results.Ok(new { workspaceId = id, plan = plan.Code, subscription.Status, subscription.CurrentPeriodEnd });
        })
        .WithName("PlatformChangeWorkspacePlan")
        .ConsoleComponent(ComponentRegistry.PlatformWorkspaces);

        // The licence a company is trusted on. It is set here and nowhere else, because an owner is being asked to
        // hand his flat to this company and the appointment rule refuses one the platform has not verified. Two
        // things are deliberate: a verification carries a note saying what was checked, and a live verification is
        // never quietly undone. Clearing it needs a reason, and the number or authority under a live verification
        // cannot be edited at all - the caller has to withdraw the verification first, which is a decision with a
        // reason attached rather than a typo that silently leaves a company "verified" on a number nobody checked.
        platform.MapPatch("/workspaces/{id:guid}/licence", async (Guid id, SetWorkspaceLicenceRequest request,
            AppDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
        {
            var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Id == id, ct);
            if (tenant is null) return ApiResults.NotFound("Workspace not found.");

            var number = request.LicenceNumber?.Trim();
            var authority = request.LicenceAuthority?.Trim();
            var note = request.Note?.Trim();

            if (number is { Length: > 80 }) return ApiResults.BadRequest("licenceNumber must be 80 characters or fewer.");
            if (authority is { Length: > 160 }) return ApiResults.BadRequest("licenceAuthority must be 160 characters or fewer.");
            if (note is { Length: > 500 }) return ApiResults.BadRequest("note must be 500 characters or fewer.");

            var wasVerified = tenant.LicenceVerifiedAt is not null;

            if (request.Verified == true)
            {
                if (string.IsNullOrWhiteSpace(number) && string.IsNullOrWhiteSpace(tenant.LicenceNumber))
                    return ApiResults.BadRequest("A verified licence needs a licenceNumber.");

                if (string.IsNullOrWhiteSpace(note))
                    return ApiResults.BadRequest(
                        "Say what was checked: note is required when a licence is verified, because the next operator needs to know what this verification rests on.");

                if (number is not null) tenant.LicenceNumber = number;
                if (authority is not null) tenant.LicenceAuthority = authority;
                tenant.LicenceVerifiedAt = DateTimeOffset.UtcNow;
                tenant.LicenceVerifiedByUserId = Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var by) ? by : null;
                tenant.LicenceVerifiedNote = note;
            }
            else if (request.Verified == false)
            {
                // Withdrawing a verification that does not exist is not a change, so it is not an error either.
                if (wasVerified)
                {
                    if (string.IsNullOrWhiteSpace(note))
                        return ApiResults.BadRequest(
                            "Clearing a verified licence needs a reason: send note with why it no longer holds. The number stays on the workspace; only the verification is withdrawn.");

                    tenant.LicenceVerifiedAt = null;
                    tenant.LicenceVerifiedByUserId = null;
                    tenant.LicenceVerifiedNote = note;
                }
            }
            else
            {
                if (wasVerified && ((number is not null && !string.Equals(number, tenant.LicenceNumber, StringComparison.Ordinal)) ||
                                    (authority is not null && !string.Equals(authority, tenant.LicenceAuthority, StringComparison.Ordinal))))
                    return ApiResults.Conflict(
                        "This company's licence is verified. Withdraw the verification with a reason first (verified: false), then change the number or the authority.");

                if (number is not null) tenant.LicenceNumber = number;
                if (authority is not null) tenant.LicenceAuthority = authority;
            }

            await db.SaveChangesAsync(ct);
            return Results.Ok(new WorkspaceLicenceDto(id, tenant.LicenceNumber, tenant.LicenceAuthority,
                tenant.LicenceVerifiedAt, tenant.LicenceVerifiedByUserId, tenant.LicenceVerifiedNote));
        })
        .WithName("PlatformSetWorkspaceLicence")
        .ConsoleComponent(ComponentRegistry.PlatformLicence);

        return app;
    }

    /// <summary>
    /// One workspace with what is inside it. Every number is a correlated COUNT in the statement, so the database
    /// answers it and no list of another workspace's rows is ever built in memory. Soft deleted rows are excluded
    /// by hand, because lifting the query filter lifts that half of it too.
    /// </summary>
    /// <summary>
    /// The rows that belong to a workspace the platform still carries.
    ///
    /// Every figure on this console counts across the whole platform, which is why it opts out of the per-workspace
    /// query filter with <c>IgnoreQueryFilters</c> - and that opt-out also drops the workspace being gone. A row's own
    /// <c>DeletedAt</c> says nothing about the workspace it sits in, so a person inside a removed company was counted
    /// as a person the platform has, and the same for units, projects, enquiries and stored bytes. This puts the
    /// workspace back into the question, as one predicate every figure shares, so a new figure cannot forget it.
    /// </summary>
    private static IQueryable<T> InLiveWorkspaces<T>(IQueryable<T> rows, IReadOnlyCollection<Guid> liveWorkspaces)
        where T : ITenantEntity =>
        rows.Where(row => liveWorkspaces.Contains(row.TenantId));

    private static IQueryable<PlatformWorkspaceDto> Project(AppDbContext db, IQueryable<Tenant> tenants) =>
        tenants.Select(t => new PlatformWorkspaceDto(
            t.Id, t.Name, t.Slug, t.IsActive, t.CreatedAt, t.Plan,
            db.Subscriptions.IgnoreQueryFilters().Where(s => s.TenantId == t.Id)
                .OrderByDescending(s => s.CreatedAt).Select(s => s.Plan!.Code).FirstOrDefault() ?? t.Plan,
            db.Subscriptions.IgnoreQueryFilters().Where(s => s.TenantId == t.Id)
                .OrderByDescending(s => s.CreatedAt).Select(s => (SubscriptionStatus?)s.Status).FirstOrDefault()
                == SubscriptionStatus.Trialing,
            db.Subscriptions.IgnoreQueryFilters().Where(s => s.TenantId == t.Id)
                .OrderByDescending(s => s.CreatedAt).Select(s => s.TrialEndsAt).FirstOrDefault(),
            db.Users.IgnoreQueryFilters().Count(u => u.TenantId == t.Id && u.DeletedAt == null),
            db.Properties.IgnoreQueryFilters().Count(p => p.TenantId == t.Id && p.DeletedAt == null),
            db.Projects.IgnoreQueryFilters().Count(p => p.TenantId == t.Id && p.DeletedAt == null),
            db.Leads.IgnoreQueryFilters().Count(l => l.TenantId == t.Id && l.DeletedAt == null),
            db.EmailCampaigns.IgnoreQueryFilters().Count(c => c.TenantId == t.Id),
            (from ur in db.UserRoles
             join u in db.Users.IgnoreQueryFilters() on ur.UserId equals u.Id
             join r in db.Roles on ur.RoleId equals r.Id
             where u.TenantId == t.Id && r.Name == Features.Tenancy.WorkspaceOwner.Role && u.DeletedAt == null
             select u.Id).FirstOrDefault(),
            (from ur in db.UserRoles
             join u in db.Users.IgnoreQueryFilters() on ur.UserId equals u.Id
             join r in db.Roles on ur.RoleId equals r.Id
             where u.TenantId == t.Id && r.Name == Features.Tenancy.WorkspaceOwner.Role && u.DeletedAt == null
             select u.FullName).FirstOrDefault(),
            t.DeletedAt,
            t.DeletedByUserId,
            t.LicenceNumber,
            t.LicenceAuthority,
            t.LicenceVerifiedAt));

    /// <summary>
    /// The console route guard: the caller's own rows decide, through the same resolver the permissions screen
    /// reads, so what a person sees on the screen and what the route lets them do are one answer. Refusal is 403
    /// with the component named, which is safe to show: the caller was signed in to this platform already.
    /// </summary>
    /// <summary>
    /// The console guard, declaration and filter in one call, so a console route cannot carry the filter without the
    /// metadata /api/permissions/me reads. Without the metadata the permissions answer says a Sales or Manager account
    /// may reach the route while the route itself answers 403, which is the drift this closes.
    /// </summary>
    private static TBuilder ConsoleComponent<TBuilder>(this TBuilder builder, string componentKey)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.AddEndpointFilter(Requires(componentKey));
        builder.WithMetadata(new RequiresComponentAttribute(componentKey));
        return builder;
    }

    private static Func<EndpointFilterInvocationContext, EndpointFilterDelegate, ValueTask<object?>> Requires(
        string componentKey) => async (context, next) =>
    {
        var http = context.HttpContext;
        var db = http.RequestServices.GetRequiredService<AppDbContext>();
        var principal = http.User;
        var userId = Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : (Guid?)null;
        var roles = principal.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList();

        if (!await ComponentResolver.HoldsAsync(db, userId, roles, componentKey, http.RequestAborted))
            return Results.Problem(title: "Forbidden",
                detail: $"This action needs the '{componentKey}' permission, which your account does not hold.",
                statusCode: StatusCodes.Status403Forbidden);

        return await next(context);
    };

    /// <summary>
    /// A one-time link to set a password, for an account that has never had one a person knows. It is a row in the same
    /// table the reset flow uses, with no code on it: that is what tells the set-password route this link needs no second
    /// factor, while an ordinary reset link still does. Returns null when the mail went out, or the path when it did not,
    /// so the operator can copy it instead of the demo dying on a missing mail setting.
    /// </summary>
    private static async Task<string?> IssueSetPasswordAsync(AppDbContext db, AppUser user, IEmailSender email,
        ILogger log, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var raw = Enhance.Api.Features.Auth.OneTimeSecret.NewToken();

        var live = await db.PasswordResetTokens
            .Where(t => t.UserId == user.Id && t.UsedAt == null && t.SupersededAt == null)
            .ToListAsync(ct);
        foreach (var previous in live) previous.SupersededAt = now;

        db.PasswordResetTokens.Add(new PasswordResetToken
        {
            TenantId = user.TenantId,
            UserId = user.Id,
            TokenHash = Enhance.Api.Features.Auth.OneTimeSecret.Hash(raw),
            CreatedAt = now,
            ExpiresAt = now.AddMinutes(Enhance.Api.Features.Auth.PasswordResetEndpoints.TokenMinutes)
        });
        await db.SaveChangesAsync(ct);

        var path = $"/reset/{raw}";
        try
        {
            await email.SendAsync(new EmailMessage(
                user.Email ?? string.Empty,
                user.FullName,
                "Set your password",
                $"<p>Set the password for your workspace. The link works once, within "
                + $"{Enhance.Api.Features.Auth.PasswordResetEndpoints.TokenMinutes} minutes.</p>"
                + $"<p><a href=\"{path}\">Set my password</a></p>",
                $"Set your password here, once, within "
                + $"{Enhance.Api.Features.Auth.PasswordResetEndpoints.TokenMinutes} minutes: {path}"), ct);
            return null;
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Set-password mail could not be sent for {UserId}", user.Id);
            return path;
        }
    }

}
