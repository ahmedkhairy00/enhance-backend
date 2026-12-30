using System.Security.Claims;
using System.Text.Json.Serialization;
using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Enhance.Api.Features.Permissions;
using Enhance.Api.Features.Teams;

namespace Enhance.Api.Features.Admin;

/// <summary>
/// The board's figures. A count whose route this person may not read is absent rather than zero: the screen drew a
/// refusal as 0, and "0 properties" on a workspace holding two is not a missing figure but a false one. Enquiries are
/// the one figure that is scoped rather than withheld - a broker's book, a manager's team, an admin's workspace - so
/// they carry the scope they were counted at, and the tile can say whose they are.
/// </summary>
public sealed record AdminOverviewDto
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? Properties { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? PublishedProperties { get; init; }
    /// <summary>Whose units the count is: the workspace's, the caller's team's, or the caller's own.</summary>
    public string PropertiesScope { get; init; } = "workspace";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? Projects { get; init; }
    public int Leads { get; init; }
    public int NewLeads { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? Users { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? ActiveUsers { get; init; }
    /// <summary>Whose people the count is, when there is a count at all.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? UsersScope { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? MediaAssets { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public long? StorageBytes { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? Campaigns { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? Translations { get; init; }
    public string Tenant { get; init; } = string.Empty;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? Tenants { get; init; }
    public string Scope { get; init; } = "workspace";
    /// <summary>Whose enquiries the two enquiry counts are: the workspace's, the caller's team's, or the caller's own.</summary>
    public string LeadsScope { get; init; } = "workspace";
}

public sealed record AdminUserDto(Guid Id, string Email, string FullName, string? JobTitle, bool IsActive,
    string[] Roles, DateTimeOffset CreatedAt, string? AvatarUrl, string[] RoleLabels,
    Guid? TeamId = null, string? TeamName = null);

public sealed record CreateUserRequest(string Email, string FullName, string Password, string Role, string? JobTitle);

public sealed record SetActiveRequest(bool IsActive);

public sealed record ChangeUserEmailRequest(string Email);

public sealed record TenantDto(Guid Id, string Slug, string Name, string? PrimaryDomain, bool UsesDedicatedDatabase, string Plan, bool IsActive);

public sealed record AudienceRoleCountDto(string Role, int Count);

/// <summary>
/// How many people each audience holds, so a sender sees an empty group as empty before a send rather than after one.
/// The roles are the workspace's own, and a role with nobody in it is listed with a zero.
/// </summary>
public sealed record AudiencePreviewDto(int Users, int Leads, int Everyone, IReadOnlyList<AudienceRoleCountDto> Roles,
    int UnitOwners, int Vips, IReadOnlyList<string> AllowedAudiences,
    /// <summary>
    /// True when the caller runs the workspace, so the composer offers him the teams to address. A manager's campaign
    /// is already his team's and a broker's is already his book: neither is offered a target he cannot use.
    /// </summary>
    bool CanTargetTeams);

public static class AdminEndpoints
{
    public static IEndpointRouteBuilder MapAdminEndpoints(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/admin").WithTags("Admin").RequireAuthorization("Admin");

        // People are a privilege rather than a role: reading who works here, and adding somebody, are two components an
        // admin grants. So these two routes carry the Staff policy and let the components decide, which is what lets a
        // manager who is hiring add a broker without being made an admin.
        var people = app.MapGroup("/admin/users").WithTags("Admin: Users").RequireAuthorization("Staff");

        // The dashboard is for everyone who can open the back office, but the numbers are scoped by the same boundary
        // every other screen asks: an admin reads the workspace, a manager reads the team they run, a broker their own
        // book. A screen that refuses the person whose numbers it shows is a broken screen, and a screen that shows a
        // salesperson the whole team's figures is a leak. Scope says which one the caller is looking at.
        app.MapGet("/admin/overview", async (AppDbContext db, ITenantInfo tenantInfo, ClaimsPrincipal user,
            IAuthorizationService authorization, CancellationToken ct) =>
        {
            var access = await TeamScope.ResolveAsync(db, user, ct);
            if (access is null) return ApiResults.Forbidden();

            var scope = !access.SeesMoreThanSelf ? "mine" : access.SeesAll ? "workspace" : "team";
            var visible = !access.SeesMoreThanSelf ? new HashSet<Guid> { access.ViewerId } : access.VisibleUserIds;

            // What this person may read, asked of the same policies and components the routes themselves carry, so the
            // board and the screen behind it cannot answer differently.
            var userId = Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var parsed) ? parsed : (Guid?)null;
            var roles = user.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList();
            var components = await ComponentResolver.ResolveAsync(db, userId, roles, ct);
            async Task<bool> MayReadAsync(string policy, params string[] keys)
            {
                if (!(await authorization.AuthorizeAsync(user, policy)).Succeeded) return false;
                return keys.All(key => components.TryGetValue(key, out var state) && state.Visible);
            }

            // A count of a thing nobody owns - the units in the workspace, the people in it, its pictures, its
            // interface text - is the workspace's count for anybody allowed to read the route behind it. It used to be
            // scoped to the caller and then zeroed for whoever was not "wide", so a manager was told their workspace
            // held no units and no people while they were allowed to open the screens that list both.
            var mayProjects = await MayReadAsync("Manager", ComponentRegistry.AdminListings);
            var mayPeople = await MayReadAsync("Staff", "admin.users");
            var mayMedia = await MayReadAsync("Manager", "admin.media");
            var mayCampaigns = await MayReadAsync("Staff", ComponentRegistry.AdminCampaigns);
            var mayContent = await MayReadAsync("Manager", ComponentRegistry.AdminContent);

            // The scoped figures - enquiries, units, people - count what this person is looking at, and each says which
            // that is, so a tile can never read as the workspace's while it counts a team. Absent is reserved for a role
            // with no relationship to the data at all, not for one whose relationship is narrower than the workspace's.
            var leads = db.Leads.AsQueryable();
            var properties = db.Properties.AsQueryable();
            var users = db.Users.AsQueryable();
            if (!access.SeesAll)
            {
                leads = leads.Where(l => l.OwnerId != null && visible.Contains(l.OwnerId.Value));
                properties = properties.Where(p => p.AgentId != null && visible.Contains(p.AgentId.Value));
                users = users.Where(u => visible.Contains(u.Id));
            }

            // A broker has no people: the list is not theirs to read and there is no smaller count of it to give them.
            var seesPeople = access.SeesMoreThanSelf;

            var overview = new AdminOverviewDto
            {
                Properties = await properties.CountAsync(ct),
                PublishedProperties = await properties.CountAsync(p => p.IsPublished, ct),
                PropertiesScope = scope,
                Projects = mayProjects ? await db.Projects.CountAsync(ct) : null,
                Leads = await leads.CountAsync(ct),
                NewLeads = await leads.CountAsync(l => l.Status == LeadStatus.New, ct),
                Users = seesPeople ? await users.CountAsync(ct) : null,
                ActiveUsers = seesPeople ? await users.CountAsync(u => u.IsActive, ct) : null,
                UsersScope = seesPeople ? scope : null,
                MediaAssets = mayMedia ? await db.MediaAssets.CountAsync(ct) : null,
                StorageBytes = mayMedia ? await db.MediaAssets.SumAsync(m => (long?)m.SizeBytes, ct) ?? 0 : null,
                Campaigns = mayCampaigns ? await db.EmailCampaigns.CountAsync(ct) : null,
                Translations = mayContent ? await db.Translations.CountAsync(ct) : null,
                Tenant = tenantInfo.Slug,
                Tenants = user.IsInRole(ComponentRegistry.OperatorRole)
                    ? await db.Tenants.CountAsync(t => t.IsActive, ct)
                    : null,
                Scope = scope,
                LeadsScope = scope
            };
            return Results.Ok(overview);
        })
        .RequireAuthorization("Staff")
        .RequireComponent("admin.overview")
        .WithName("AdminOverview");

        people.MapGet("/", async (AppDbContext db, CancellationToken ct, int page = 1, int pageSize = 25) =>
        {
            var (currentPage, size, skip) = Paging.Normalize(page, pageSize);
            var total = await db.Users.CountAsync(ct);
            var users = await db.Users.AsNoTracking().OrderByDescending(u => u.CreatedAt).Skip(skip).Take(size).ToListAsync(ct);
            var ids = users.Select(u => u.Id).ToList();
            var roles = await (from ur in db.UserRoles join r in db.Roles on ur.RoleId equals r.Id
                               where ids.Contains(ur.UserId)
                               select new { ur.UserId, Role = r.Name }).ToListAsync(ct);

            var teamNames = await db.Teams.AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.Name, ct);
            var mapped = users.Select(u => new AdminUserDto(u.Id, u.Email ?? string.Empty, u.FullName, u.JobTitle, u.IsActive,
                roles.Where(r => r.UserId == u.Id).Select(r => r.Role ?? string.Empty).ToArray(), u.CreatedAt, u.AvatarUrl,
                RoleLabels.Of(roles.Where(r => r.UserId == u.Id).Select(r => r.Role ?? string.Empty)),
                u.TeamId,
                u.TeamId is { } teamId && teamNames.TryGetValue(teamId, out var teamName) ? teamName : null)).ToList();
            return Results.Ok(new PagedResult<AdminUserDto>(mapped, currentPage, size, total));
        })
        .RequireComponent("admin.users");

        people.MapPost("/", async (CreateUserRequest request, UserManager<AppUser> users, AppDbContext db,
            ILookupNormalizer lookup, Enhance.Api.Infrastructure.Subscriptions.EntitlementService entitlements,
            ClaimsPrincipal principal, CancellationToken ct) =>
        {
            var role = string.IsNullOrWhiteSpace(request.Role) ? "Editor" : request.Role;
            var errors = new FieldErrors()
                .Email("email", request.Email)
                .Length("fullName", request.FullName ?? request.Email, RuleSet.NameMin, RuleSet.NameMax)
                .Length("password", request.Password, RuleSet.PasswordMin, RuleSet.PasswordMax)
                .In("role", role, RuleSet.Roles)
                .Custom("jobTitle", request.JobTitle is { Length: > 80 }, "jobTitle must be at most 80 characters.")
                // The machine-readable half: a screen composes its own words from these, in its own language.
                .Code("email", "user.email_invalid")
                .Code("fullName", "user.full_name_length",
                    new Dictionary<string, object?> { ["min"] = RuleSet.NameMin, ["max"] = RuleSet.NameMax })
                .Code("password", "user.password_length",
                    new Dictionary<string, object?> { ["min"] = RuleSet.PasswordMin, ["max"] = RuleSet.PasswordMax })
                .Code("role", "user.role_invalid", new Dictionary<string, object?> { ["allowed"] = RuleSet.Roles })
                .Code("jobTitle", "user.job_title_length", new Dictionary<string, object?> { ["max"] = 80 });
            if (errors.Any) return errors.Problem();

            // A workspace has one Admin, its owner, who creates the managers and sets what each may see. A second
            // Admin would be somebody the owner cannot switch off, and two of them is two answers to every question
            // about who is in charge.
            if (string.Equals(role, Features.Tenancy.WorkspaceOwner.Role, StringComparison.OrdinalIgnoreCase))
                return new FieldErrors().Custom("role", true,
                        "A workspace has one Admin, its owner. Invite this person as a Manager and set their permissions from the permission screen.")
                    .Code("role", "role.admin_exists").Problem();

            // Who may hand out what is written down, not inferred. A manager holding the create grant adds brokers and
            // nothing else: an Editor is a content role he was not given the ability to add, and a Manager or an Admin
            // is his own level or above. The rank ceiling below is the second line, so a mistake in the list still
            // cannot mint a role above the caller.
            var callerRoles = principal.FindAll(ClaimTypes.Role).Select(claim => claim.Value).ToList();
            var creatable = Enhance.Api.Domain.Validation.RoleLabels.CreatableBy(callerRoles);
            if (!creatable.Contains(role, StringComparer.OrdinalIgnoreCase))
                return new FieldErrors().Custom("role", true,
                        $"You can add a person in one of these roles: {string.Join(", ", creatable)}. {Enhance.Api.Domain.Validation.RoleLabels.Of(role)} is not one of them.")
                    .Code("role", "role.not_creatable_by_you",
                        new Dictionary<string, object?> { ["role"] = role, ["allowed"] = creatable })
                    .Problem();
            if (!Enhance.Api.Domain.Validation.RoleLabels.MayGrant(callerRoles, role))
                return new FieldErrors().Custom("role", true,
                        $"You can add a person in a role below your own. {Enhance.Api.Domain.Validation.RoleLabels.Of(role)} is not one of them.")
                    .Code("role", "role.above_own",
                        new Dictionary<string, object?> { ["role"] = role })
                    .Problem();

            // A person is a seat, and a plan says how many seats it sells. Without this an expired or small plan
            // could keep adding people forever, which is the trial that never ends.
            var seatLimit = await entitlements.DenyReasonAsync(Enhance.Api.Infrastructure.Subscriptions.PlanLimit.Users, 1, ct);
            if (seatLimit is not null)
                return ApiResults.Forbidden(seatLimit, "plan.users_limit");

            // The account table is shared by every workspace, so an email is unique across the platform, not just
            // inside this one. Identity's own check only sees this workspace (every user query is tenant filtered),
            // so it passes and the insert then hits the unique index: that used to answer 500. Ask the question
            // across the platform and answer it as a field error. It says nothing about which workspace holds it.
            var normalized = lookup.NormalizeEmail(request.Email.Trim()) ?? request.Email.Trim().ToUpperInvariant();
            if (await db.Users.IgnoreQueryFilters().AnyAsync(
                    u => u.NormalizedEmail == normalized || u.NormalizedUserName == normalized, ct))
                return new FieldErrors().Custom("email", true, "That email already has an account on the platform.")
                    .Code("email", "user.email_taken").Problem();

            var user = new AppUser
            {
                UserName = request.Email.Trim(),
                Email = request.Email.Trim(),
                FullName = string.IsNullOrWhiteSpace(request.FullName) ? request.Email.Trim() : request.FullName.Trim(),
                JobTitle = request.JobTitle,
                EmailConfirmed = true
            };
            var created = await users.CreateAsync(user, request.Password);
            if (!created.Succeeded) return ApiResults.BadRequest(string.Join(" ", created.Errors.Select(e => e.Description)));
            await users.AddToRoleAsync(user, role);
            return Results.Created($"/api/admin/users/{user.Id}", new { user.Id, user.Email, role });
        })
        .RequireComponent("admin.users")
        .RequireComponent(ComponentRegistry.AdminAccountsCreate);

        // An address is this person's login name, so a typo in it used to be permanent: nothing in the application
        // could correct one, and the only way out was a second account. It is one route behind the same door as the
        // other user mutations, and it answers the uniqueness question the create route already answers: the account
        // table is shared by every workspace, so an address is unique across the platform, not just inside this one.
        // It writes the address and the user name behind it, and nothing else: the role, the workspace, the active
        // flag and the sessions are left exactly as they were, so the owner cannot be moved out of the workspace by
        // a rename and a signed in person is not thrown out by a typo fix.
        admin.MapPatch("/users/{id:guid}/email", async (Guid id, ChangeUserEmailRequest request, UserManager<AppUser> users,
            AppDbContext db, ILookupNormalizer lookup, CancellationToken ct) =>
        {
            var user = await users.FindByIdAsync(id.ToString());
            if (user is null) return ApiResults.NotFound("User not found.");

            var errors = new FieldErrors().Email("email", request.Email).Code("email", "user.email_invalid");
            if (errors.Any) return errors.Problem();

            var trimmed = request.Email.Trim();
            var normalized = lookup.NormalizeEmail(trimmed) ?? trimmed.ToUpperInvariant();

            if (await db.Users.IgnoreQueryFilters().AnyAsync(
                    u => u.Id != id && (u.NormalizedEmail == normalized || u.NormalizedUserName == normalized), ct))
                return new FieldErrors().Custom("email", true, "That email already has an account on the platform.")
                    .Code("email", "user.email_taken").Problem();

            if (string.Equals(user.NormalizedEmail, normalized, StringComparison.Ordinal))
                return Results.Ok(new { user.Id, user.Email });

            var setEmail = await users.SetEmailAsync(user, trimmed);
            if (!setEmail.Succeeded)
                return ApiResults.BadRequest(string.Join(" ", setEmail.Errors.Select(e => e.Description)));

            var setUserName = await users.SetUserNameAsync(user, trimmed);
            if (!setUserName.Succeeded)
                return ApiResults.BadRequest(string.Join(" ", setUserName.Errors.Select(e => e.Description)));

            return Results.Ok(new { user.Id, user.Email });
        })
        .RequireComponent("admin.users")
        .WithName("ChangeUserEmail");

        admin.MapPatch("/users/{id:guid}/active", async (Guid id, SetActiveRequest request, UserManager<AppUser> users,
            AppDbContext db, CancellationToken ct) =>
        {
            var user = await users.FindByIdAsync(id.ToString());
            if (user is null) return ApiResults.NotFound("User not found.");

            if (!request.IsActive)
            {
                if (await Features.Tenancy.WorkspaceOwner.IsAsync(db, id, ct))
                    return ApiResults.BadRequest("The workspace owner cannot be deactivated: there is nobody above them in the workspace to switch them back on.");

                // An enquiry cannot be left on an account nobody can sign in to. Switching a person off is refused
                // while they hold open work, and the refusal says how many and where to hand them over, so the admin
                // can finish the job in one action instead of hunting through the board for what they lost.
                var openLeads = await db.Leads.CountAsync(l =>
                    l.OwnerId == id && l.Status != LeadStatus.Closed && l.Status != LeadStatus.Spam, ct);
                if (openLeads > 0)
                {
                    return Results.Problem(
                        title: "This person still holds open enquiries",
                        detail: $"{user.FullName} holds {openLeads} open enquir{(openLeads == 1 ? "y" : "ies")}. "
                                + $"Hand them over first: POST /api/admin/users/{id}/handover moves every one of them by the same rule a new enquiry follows.",
                        statusCode: StatusCodes.Status409Conflict,
                        extensions: new Dictionary<string, object?>
                        {
                            ["userId"] = id,
                            ["openLeads"] = openLeads,
                            ["handoverUrl"] = $"/api/admin/users/{id}/handover"
                        });
                }
            }

            user.IsActive = request.IsActive;
            await users.UpdateAsync(user);
            return Results.NoContent();
        })
        .RequireComponent("admin.users");

        // The one action that unblocks a deactivation: every open enquiry this person holds is moved by the routing
        // rule itself, never by a bulk update, and each move records its reason the way the router records it. It is
        // here, behind the same door as switching the person off, because it is the same job.
        admin.MapPost("/users/{id:guid}/handover", async (Guid id, UserManager<AppUser> users, AppDbContext db,
            Enhance.Api.Infrastructure.Leads.LeadRoutingService routing, ClaimsPrincipal principal, CancellationToken ct) =>
        {
            var user = await users.FindByIdAsync(id.ToString());
            if (user is null) return ApiResults.NotFound("User not found.");

            // Who pressed it, recorded on every move this makes: the enquiry keeps the name of the person it came
            // from, and the row also says who handed it on, the way a hand-made reassignment already does.
            var byUserId = Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId)
                ? actorId
                : (Guid?)null;
            var byUserName = principal.FindFirstValue(ClaimTypes.Name) ?? string.Empty;

            var result = await routing.HandoverAsync(id, byUserId, byUserName, ct);
            return Results.Ok(new
            {
                userId = id,
                name = user.FullName,
                moved = result.Moved,
                unassigned = result.Unassigned,
                leads = result.Leads
            });
        })
        .RequireComponent("admin.users")
        .WithName("HandoverUserLeads");

        admin.MapGet("/tenants", async (AppDbContext db, UserManager<AppUser> users, ClaimsPrincipal user, CancellationToken ct) =>
        {
            // A workspace admin runs one workspace; the list of every workspace on the platform is the
            // operator's view and belongs to the platform-owner role, which signup never grants. The scope
            // comes from the caller's own record, not from the host the request arrived on, so a crafted
            // header cannot widen it.
            var query = db.Tenants.AsNoTracking();
            if (!user.IsInRole("PlatformOwner"))
            {
                var me = await users.FindByIdAsync(user.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty);
                if (me is null) return Results.Ok(Array.Empty<TenantDto>());
                var ownTenantId = me.TenantId;
                query = query.Where(t => t.Id == ownTenantId);
            }
            var tenants = await query.OrderBy(t => t.CreatedAt).ToListAsync(ct);
            return Results.Ok(tenants.Select(t => new TenantDto(t.Id, t.Slug, t.Name, t.PrimaryDomain,
                !string.IsNullOrWhiteSpace(t.ConnectionString), t.Plan, t.IsActive)).ToList());
        });

        // Outside the Admin group on purpose: sending a campaign is the broker's and the manager's job too, and an
        // audience is only the composer's question asked one step early. What comes back is the audiences this caller
        // may actually use, so the composer offers those rather than guessing from a count.
        app.MapGet("/admin/audiences", async (AppDbContext db, ClaimsPrincipal user, CancellationToken ct,
            string? teams = null) =>
        {
            var callerRoles = user.FindAll(ClaimTypes.Role).Select(claim => claim.Value).ToList();
            if (!Enhance.Api.Features.Email.CampaignAudienceRules.MayCompose(callerRoles)) return ApiResults.Forbidden();
            var workspaceWide = Enhance.Api.Features.Email.CampaignAudienceRules.ComposesForTheWorkspace(callerRoles);
            var allowed = Enhance.Api.Features.Email.CampaignAudienceRules.AllowedFor(callerRoles);
            // An audience is the same boundary as everything beside it: a manager counts the team they run, so a
            // sender cannot mail a group the screen next to this one would not show them. The admin counts the
            // workspace, and a workspace with no teams answers as it always did.
            var access = await TeamScope.ResolveAsync(db, user, ct);
            if (access is null) return ApiResults.Forbidden();
            IReadOnlySet<Guid>? visible = access.SeesAll ? null : access.VisibleUserIds;

            // The composer's target, asked as a number before anything is written. A target is only the caller's to
            // choose when the whole workspace is already his to mail, and a team he cannot see is not a number he may
            // read - so it is refused rather than answered with another team's.
            var named = Enhance.Api.Features.Email.CampaignTarget.Parse(teams);
            if (named.Count > 0)
            {
                if (!access.SeesAll) return ApiResults.Forbidden("Your campaign reaches your own team.");
                var known = await db.Teams.AsNoTracking().Where(team => named.Contains(team.Id))
                    .Select(team => team.Id).ToListAsync(ct);
                if (known.Count != named.Count)
                    return new FieldErrors().Custom("teams", true, "One of those teams is not in this workspace.").Problem();
                visible = await Enhance.Api.Features.Email.CampaignTarget.MemberIdsAsync(db, known, ct);
            }

            var userRows = db.Users.AsNoTracking().Where(u => u.IsActive && u.Email != null);
            // The number the composer shows has to be the number the send reaches: closed is out here for the same
            // reason it is out in CampaignAudience.
            var leadRows = db.Leads.AsNoTracking()
                .Where(l => l.Status != LeadStatus.Spam && l.Status != LeadStatus.Closed);
            var contractRows = db.Contracts.AsNoTracking().Where(c => c.Status != ContractStatus.Cancelled);
            if (visible is not null)
            {
                userRows = userRows.Where(u => visible.Contains(u.Id));
                leadRows = leadRows.Where(l => l.OwnerId != null && visible.Contains(l.OwnerId.Value));
                contractRows = contractRows.Where(c => c.OwnerId != null && visible.Contains(c.OwnerId.Value));
            }

            var users = await userRows.CountAsync(ct);
            var leads = await leadRows.Select(l => l.Email).Distinct().CountAsync(ct);

            var userRoles = await db.UserRoles.AsNoTracking().ToListAsync(ct);
            var roleRows = await db.Roles.AsNoTracking().Select(r => new { r.Id, r.Name }).ToListAsync(ct);
            var activeUsers = await userRows.Select(u => u.Id).ToListAsync(ct);
            // The workspace's own five roles only. PlatformOwner is a platform account, not a group of people a
            // sender can mail, and a brokerage admin should not learn from this list that one exists in their
            // workspace. If it ever needs to be mailable that is its own decision, with its own name.
            var roles = roleRows
                .Where(role => role.Name != null && RuleSet.Roles.Contains(role.Name, StringComparer.OrdinalIgnoreCase))
                .Select(role => new AudienceRoleCountDto(role.Name!,
                    userRoles.Count(ur => ur.RoleId == role.Id && activeUsers.Contains(ur.UserId))))
                .OrderByDescending(row => row.Count)
                .ToList();

            // The sellers on contracts are a name and a phone, not an account: there is nobody to email. The number is
            // reported so the sender sees that, instead of a group that quietly sends to nobody.
            var unitOwners = await contractRows
                .Where(c => c.BuyerPhone != null)
                .Select(c => c.BuyerPhone).Distinct().CountAsync(ct);

            // The VIP list is what an admin marked by hand, so it is counted from the mark and not from anything
            // inferred. Spam is left out for the same reason a campaign never mails it.
            var vips = await leadRows.CountAsync(l => l.IsVip, ct);

            // A broker is not told a number he may not use: reporting zero staff would read as "nobody works here".
            if (!workspaceWide)
                return Results.Ok(new AudiencePreviewDto(0, leads, leads, Array.Empty<AudienceRoleCountDto>(), 0, vips,
                    allowed, access.SeesAll));

            return Results.Ok(new AudiencePreviewDto(users, leads, users + leads, roles, unitOwners, vips, allowed,
                access.SeesAll));
        })
        .RequireAuthorization("Staff")
        // The route's policy says every staff role may call it, and the handler then refuses an editor: composing a
        // campaign is the campaigns switch, not the whole console. Declared here so the permission map says the same
        // thing the handler does, instead of offering an editor a picker that answers 403 on the click.
        .RequireComponent(ComponentRegistry.AdminCampaigns)
        .WithTags("Admin");

        // Deleted records: the way back for anything with commercial meaning. This is the only screen that reads
        // marked rows, and it is the only place a restore happens.
        admin.MapGet("/deleted", async (AppDbContext db, CancellationToken ct) =>
        {
            var tenant = db.CurrentTenantId;
            var rows = new List<DeletedRecordDto>();

            var projects = await db.Projects.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.DeletedAt != null && (tenant == Guid.Empty || x.TenantId == tenant))
                .OrderByDescending(x => x.DeletedAt).Take(200).ToListAsync(ct);
            rows.AddRange(projects.Select(x => new DeletedRecordDto("project", x.Id, x.Name, x.Slug, x.DeletedAt, x.DeletedByUserId, null, x.DeletedReason)));

            var properties = await db.Properties.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.DeletedAt != null && (tenant == Guid.Empty || x.TenantId == tenant))
                .OrderByDescending(x => x.DeletedAt).Take(200).ToListAsync(ct);
            rows.AddRange(properties.Select(x => new DeletedRecordDto("property", x.Id, x.Title, x.Slug, x.DeletedAt, x.DeletedByUserId, null, x.DeletedReason)));

            var leads = await db.Leads.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.DeletedAt != null && (tenant == Guid.Empty || x.TenantId == tenant))
                .OrderByDescending(x => x.DeletedAt).Take(200).ToListAsync(ct);
            rows.AddRange(leads.Select(x => new DeletedRecordDto("lead", x.Id, x.Name, x.Email, x.DeletedAt, x.DeletedByUserId, null, x.DeletedReason)));

            var users = await db.Users.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.DeletedAt != null && (tenant == Guid.Empty || x.TenantId == tenant))
                .OrderByDescending(x => x.DeletedAt).Take(200).ToListAsync(ct);
            rows.AddRange(users.Select(x => new DeletedRecordDto("user", x.Id, x.FullName, x.Email ?? string.Empty, x.DeletedAt, x.DeletedByUserId, null, x.DeletedReason)));

            var contracts = await db.Contracts.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.DeletedAt != null && (tenant == Guid.Empty || x.TenantId == tenant))
                .OrderByDescending(x => x.DeletedAt).Take(200).ToListAsync(ct);
            rows.AddRange(contracts.Select(x => new DeletedRecordDto("contract", x.Id,
                $"{x.ReferenceNumber} · {x.BuyerName}", x.ReferenceNumber, x.DeletedAt, x.DeletedByUserId, null, x.DeletedReason)));

            // Who did it, by name. A restore decision needs the person, not a guid, and the actor may since have
            // been deleted themselves, so the lookup includes marked rows.
            var actors = rows.Select(r => r.DeletedByUserId).Where(x => x is not null).Select(x => x!.Value).Distinct().ToList();
            if (actors.Count > 0)
            {
                var names = await db.Users.IgnoreQueryFilters().AsNoTracking()
                    .Where(u => actors.Contains(u.Id))
                    .Select(u => new { u.Id, u.FullName })
                    .ToDictionaryAsync(x => x.Id, x => x.FullName, ct);
                rows = rows.Select(r => r.DeletedByUserId is { } actor && names.TryGetValue(actor, out var name)
                    ? r with { DeletedBy = string.IsNullOrWhiteSpace(name) ? null : name }
                    : r).ToList();
            }

            return Results.Ok(rows.OrderByDescending(r => r.DeletedAt).ToList());
        });

        admin.MapPost("/deleted/{kind}/{id:guid}/restore", async (string kind, Guid id, AppDbContext db, CancellationToken ct) =>
        {
            // The restore is the one write that reads past the query filter, because a marked row is invisible to
            // every other query. It still has to stay inside the workspace: an id from another one must not be
            // found, let alone restored. So the filter is lifted only for the deleted marker, never for the tenant.
            var tenantId = db.CurrentTenantId;
            switch (kind.ToLowerInvariant())
            {
                case "project":
                {
                    var project = await db.Projects.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, ct);
                    if (project is null) return ApiResults.NotFound("Project not found.");
                    if (project.DeletedAt is null) return ApiResults.Conflict("That project is not deleted.");
                    project.Restore();
                    project.Slug = await ReclaimAsync(project.Slug, async candidate => await db.Projects.AnyAsync(x => x.Slug == candidate && x.Id != id, ct));
                    project.UpdatedAt = DateTimeOffset.UtcNow;
                    await db.SaveChangesAsync(ct);
                    return Results.Ok(new { kind = "project", id, slug = project.Slug, restored = true });
                }
                case "property":
                {
                    var property = await db.Properties.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, ct);
                    if (property is null) return ApiResults.NotFound("Property not found.");
                    if (property.DeletedAt is null) return ApiResults.Conflict("That unit is not deleted.");
                    property.Restore();
                    property.Slug = await ReclaimAsync(property.Slug, async candidate => await db.Properties.AnyAsync(x => x.Slug == candidate && x.Id != id, ct));
                    property.UpdatedAt = DateTimeOffset.UtcNow;
                    await db.SaveChangesAsync(ct);
                    return Results.Ok(new { kind = "property", id, slug = property.Slug, restored = true });
                }
                case "lead":
                {
                    var lead = await db.Leads.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, ct);
                    if (lead is null) return ApiResults.NotFound("Lead not found.");
                    if (lead.DeletedAt is null) return ApiResults.Conflict("That lead is not deleted.");
                    lead.Restore();
                    await db.SaveChangesAsync(ct);
                    return Results.Ok(new { kind = "lead", id, restored = true });
                }
                case "user":
                {
                    var user = await db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, ct);
                    if (user is null) return ApiResults.NotFound("User not found.");
                    if (user.DeletedAt is null) return ApiResults.Conflict("That user is not deleted.");
                    user.Restore();
                    await db.SaveChangesAsync(ct);
                    return Results.Ok(new { kind = "user", id, restored = true });
                }
                case "contract":
                {
                    var contract = await db.Contracts.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, ct);
                    if (contract is null) return ApiResults.NotFound("Contract not found.");
                    if (contract.DeletedAt is null) return ApiResults.Conflict("That contract is not deleted.");
                    // A contract number is never reissued. If another live contract took this one's number while it sat
                    // in the bin, putting it back would leave two papers with one number, so the restore is refused
                    // and the number is what the admin has to sort out first.
                    var taken = await db.Contracts.IgnoreQueryFilters().AsNoTracking()
                        .AnyAsync(x => x.Id != id && x.TenantId == tenantId && x.DeletedAt == null
                                       && x.ReferenceNumber == contract.ReferenceNumber, ct);
                    if (taken)
                        return ApiResults.Conflict($"The reference {contract.ReferenceNumber} is used by another contract now. Give that one a different number before restoring this one.");
                    contract.Restore();
                    contract.UpdatedAt = DateTimeOffset.UtcNow;
                    await db.SaveChangesAsync(ct);
                    return Results.Ok(new { kind = "contract", id, reference = contract.ReferenceNumber, restored = true });
                }
                default:
                    return ApiResults.BadRequest("Kind must be project, property, lead, user or contract.");
            }
        });

        return app;
    }

    /// <summary>
    /// A deleted record's slug was freed with a suffix. On restore the record takes its old address back when it
    /// is still free, and otherwise keeps the suffixed one so a working link is never stolen from a live page.
    /// </summary>
    private static async Task<string> ReclaimAsync(string slug, Func<string, Task<bool>> taken)
    {
        var original = SoftDelete.OriginalSlug(slug);
        if (original is null) return slug;
        return await taken(original) ? slug : original;
    }
}

public interface ITenantInfo
{
    string Slug { get; }
}

public record DeletedRecordDto(string Kind, Guid Id, string Label, string Reference, DateTimeOffset? DeletedAt,
    Guid? DeletedByUserId, string? DeletedBy, string? DeletedReason);
