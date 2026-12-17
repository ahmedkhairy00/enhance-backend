using System.Security.Claims;
using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Enhance.Api.Infrastructure;
using Enhance.Api.Infrastructure.Email;
using Enhance.Api.Infrastructure.Storage;
using Enhance.Api.Infrastructure.Subscriptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Enhance.Api.Features.Permissions;
using Enhance.Api.Features.Teams;

namespace Enhance.Api.Features.Email;

public sealed record CampaignDto(Guid Id, string Name, string Subject, string? Preheader, string Audience,
    string? AudienceRole, string Status, int TotalCount, int SentCount, int FailedCount, int SkippedCount, int BlockCount,
    DateTimeOffset CreatedAt, DateTimeOffset? StartedAt, DateTimeOffset? CompletedAt,
    IReadOnlyList<Guid> TeamIds, IReadOnlyList<string> TeamNames, string? StatusReason);

public sealed record CampaignDetailDto(Guid Id, string Name, string Subject, string? Preheader, string HtmlBody,
    string? TextBody, IReadOnlyList<CampaignBlock> Blocks, string Audience, string? AudienceRole, string Status,
    int TotalCount, int SentCount, int FailedCount, int SkippedCount, DateTimeOffset CreatedAt,
    IReadOnlyList<CampaignRecipientDto> Recipients, IReadOnlyList<Guid> TeamIds, IReadOnlyList<string> TeamNames,
    string? StatusReason);

public sealed record CampaignRecipientDto(string Email, string? Name, string Status, DateTimeOffset? SentAt, string? Error);

/// <summary>
/// One draft as the composer holds it. The same shape creates and saves: a campaign is a draft until it is sent, so
/// there is no second request type that could drift from the first.
/// </summary>
public sealed record CampaignDraftRequest(string Name, string Subject, string? Preheader,
    IReadOnlyList<CampaignBlock>? Blocks, string? HtmlBody, string? TextBody, string Audience, string? AudienceRole,
    string? CustomRecipients,
    /// <summary>
    /// The teams this campaign is addressed to. Empty is the whole workspace, which is what a campaign always meant.
    /// Only the caller who runs the workspace chooses them; a manager's campaign is already his team's.
    /// </summary>
    IReadOnlyList<Guid>? TeamIds = null);

public sealed record CampaignPreviewRequest(string? Subject, string? Preheader, IReadOnlyList<CampaignBlock>? Blocks,
    string? HtmlBody, string? TextBody);

public sealed record CampaignPreviewDto(string Html, string Text, int BlockCount, int SizeBytes);

public sealed record CampaignTestRequest(string To);

/// <summary>The send step's options. A copy goes to the person who pressed send, and to nobody else.</summary>
public sealed record CampaignSendRequest(bool CopyToMe);

public sealed record CampaignTestDto(string To, string Provider, string Subject, DateTimeOffset SentAt);

public sealed record CampaignStarterDto(string Subject, string? Preheader, IReadOnlyList<CampaignBlock> Blocks);

public static class CampaignEndpoints
{
    public static IEndpointRouteBuilder MapCampaignEndpoints(this IEndpointRouteBuilder app)
    {
        // A campaign speaks for the company to its own customers. An admin and a manager address the workspace; a
        // broker addresses his own book and his own VIPs, and CampaignAudienceRules is the one place that decides it.
        // So the group carries the Staff policy and the component, and the audience rule narrows what a broker may do.
        var admin = app.MapGroup("/admin/campaigns").WithTags("Admin: Campaigns").RequireAuthorization("Staff")
            .RequireComponent("admin.campaigns");

        // A campaign belongs to the team that composed it. A manager lists their team's; the admin lists every one.
        admin.MapGet("/", async (AppDbContext db, ClaimsPrincipal principal, CancellationToken ct, int page = 1,
            int pageSize = 20) =>
        {
            var access = await TeamScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();
            var (currentPage, size, skip) = Paging.Normalize(page, pageSize);
            var query = db.EmailCampaigns.AsNoTracking();
            if (!access.SeesAll)
            {
                var authors = access.VisibleUserIds;
                query = query.Where(c => authors.Contains(c.CreatedByUserId));
            }
            var total = await query.CountAsync(ct);
            var items = await query.OrderByDescending(c => c.CreatedAt).Skip(skip).Take(size).ToListAsync(ct);
            var names = await TeamNamesAsync(db, items.SelectMany(CampaignTarget.Of), ct);
            return Results.Ok(new PagedResult<CampaignDto>(items.Select(c => ToDto(c, names)).ToList(), currentPage, size, total));
        });

        // Ahead of the id route in reading order, though the guid constraint already keeps them apart.
        admin.MapGet("/starter", async (AppDbContext db, IStorageService storage, IOptions<EmailOptions> options,
            CancellationToken ct) =>
        {
            var email = options.Value;
            var property = await db.Properties.AsNoTracking()
                .Where(p => p.IsPublished && p.Status != ListingStatus.Sold)
                .OrderByDescending(p => p.IsFeatured).ThenByDescending(p => p.CreatedAt)
                .FirstOrDefaultAsync(ct);

            string? hero = null;
            if (property is not null)
            {
                var cover = await db.MediaAssets.AsNoTracking()
                    .Where(m => m.PropertyId == property.Id && m.Kind == MediaKind.Image && m.Status == MediaStatus.Ready)
                    .OrderByDescending(m => m.IsCover).ThenBy(m => m.SortOrder)
                    .FirstOrDefaultAsync(ct);
                if (cover is not null) hero = MediaAddress.Of(cover, storage);
            }

            var blocks = CampaignBlocks.Starter(hero, $"{email.PublicWebUrl.TrimEnd('/')}/properties", property?.Id);
            return Results.Ok(new CampaignStarterDto("A home worth the move",
                "Hand-picked units in Cairo's newest districts, with the paperwork handled for you.", blocks));
        })
        .WithName("GetCampaignStarter");

        admin.MapGet("/{id:guid}", async (Guid id, AppDbContext db, ClaimsPrincipal principal,
            CancellationToken ct) =>
        {
            var access = await TeamScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();
            var campaign = await db.EmailCampaigns.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct);
            if (campaign is null || !access.CoversPerson(campaign.CreatedByUserId))
                return ApiResults.NotFound("Campaign not found.");
            var recipients = await db.EmailRecipients.AsNoTracking()
                .Where(r => r.CampaignId == id)
                .OrderBy(r => r.Status).ThenBy(r => r.Email)
                .Take(500)
                .Select(r => new CampaignRecipientDto(r.Email, r.Name, r.Status.ToString().ToLowerInvariant(), r.SentAt, r.Error))
                .ToListAsync(ct);

            var blocks = CampaignBlocks.Parse(campaign.BlocksJson).Blocks;
            var names = await TeamNamesAsync(db, CampaignTarget.Of(campaign), ct);
            return Results.Ok(new CampaignDetailDto(campaign.Id, campaign.Name, campaign.Subject, campaign.Preheader,
                campaign.HtmlBody, campaign.TextBody, blocks, campaign.Audience.ToString().ToLowerInvariant(),
                campaign.AudienceRole, campaign.Status.ToString().ToLowerInvariant(), campaign.TotalCount,
                campaign.SentCount, campaign.FailedCount, campaign.SkippedCount, campaign.CreatedAt, recipients,
                CampaignTarget.Of(campaign), CampaignTarget.Of(campaign).Select(id => names.GetValueOrDefault(id, string.Empty))
                    .Where(name => name.Length > 0).ToList(), campaign.StatusReason));
        });

        // The live preview. The server renders the email with the same composer the worker uses, so what the composer
        // shows is the message itself and not a drawing of it.
        admin.MapPost("/preview", async (CampaignPreviewRequest request, AppDbContext db, IStorageService storage,
            IOptions<EmailOptions> options, CancellationToken ct) =>
        {
            var blocks = CampaignBlocks.Normalize(request.Blocks);
            if (!blocks.Ok) return new FieldErrors().Custom("blocks", true, blocks.Error!).Problem();
            if (blocks.Blocks.Count == 0 && string.IsNullOrWhiteSpace(request.HtmlBody))
                return new FieldErrors().Custom("blocks", true, "A campaign needs at least one block, or an HTML body.").Problem();

            var email = options.Value;
            var brand = await CampaignComposer.BrandAsync(db, ct);
            var composed = await CampaignComposer.ComposeAsync(db, storage, email, brand, request.Subject ?? "Your subject line",
                request.Preheader, blocks.Blocks, request.HtmlBody, request.TextBody,
                CampaignComposer.SampleUnsubscribeUrl(email), ct);

            return Results.Ok(new CampaignPreviewDto(composed.Html, composed.Text, composed.BlockCount,
                System.Text.Encoding.UTF8.GetByteCount(composed.Html)));
        })
        .WithName("PreviewCampaign");

        admin.MapPost("/", async (CampaignDraftRequest request, AppDbContext db, ClaimsPrincipal principal,
            EntitlementService entitlements, CancellationToken ct) =>
        {
            if (await CampaignsRefused(entitlements, ct) is { } refused) return refused;
            var (blocks, errors) = ValidateDraft(request);
            if (errors.Any) return errors.Problem();
            if (!Enum.TryParse<AudienceKind>(request.Audience, true, out var audience))
                return new FieldErrors().In("audience", request.Audience, RuleSet.CampaignAudiences).Problem();
            if (audience == AudienceKind.Custom && string.IsNullOrWhiteSpace(request.CustomRecipients))
                return new FieldErrors().Required("customRecipients", request.CustomRecipients).Problem();
            if (audience == AudienceKind.Role && !RuleSet.Roles.Contains(request.AudienceRole ?? string.Empty, StringComparer.OrdinalIgnoreCase))
                return new FieldErrors().In("audienceRole", request.AudienceRole, RuleSet.Roles).Problem();
            var access = await TeamScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();
            if (await TeamsRefusedAsync(db, access, request.TeamIds, ct) is { } teamsRefused) return teamsRefused;
            // Refused when the campaign is written, not only in the selector: a hand-made request cannot mail a
            // workspace from a broker's account.
            if (!CampaignAudienceRules.MayUse(principal.FindAll(ClaimTypes.Role).Select(c => c.Value), audience))
                return new FieldErrors().Custom("audience", true,
                        "Your account mails its own enquiries and its own VIPs. Ask an admin to send to everyone.")
                    .Code("audience", "campaign.audience_not_allowed",
                        new Dictionary<string, object?> { ["allowed"] = CampaignAudienceRules.AllowedFor(principal.FindAll(ClaimTypes.Role).Select(c => c.Value)) })
                    .Problem();

            var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!Guid.TryParse(userId, out var createdBy)) return ApiResults.Unauthorized();

            var campaign = new EmailCampaign
            {
                Name = request.Name.Trim(),
                Subject = request.Subject.Trim(),
                Preheader = Blank(request.Preheader),
                BlocksJson = blocks.Blocks.Count > 0 ? CampaignBlocks.Serialize(blocks.Blocks) : null,
                HtmlBody = request.HtmlBody ?? string.Empty,
                TextBody = Blank(request.TextBody),
                Audience = audience,
                AudienceRole = audience == AudienceKind.Role ? Blank(request.AudienceRole) : null,
                CustomRecipients = Blank(request.CustomRecipients),
                AudienceTeamIds = CampaignTarget.Format(request.TeamIds ?? Array.Empty<Guid>()),
                CreatedByUserId = createdBy,
                Status = CampaignStatus.Draft
            };
            db.EmailCampaigns.Add(campaign);
            await db.SaveChangesAsync(ct);
            var createdNames = await TeamNamesAsync(db, CampaignTarget.Of(campaign), ct);
            return Results.Created($"/api/admin/campaigns/{campaign.Id}", ToDto(campaign, createdNames));
        });

        // Saving a draft. Only a draft: once a campaign is queued its body is what recipients are receiving, so the
        // record it came from stops moving.
        admin.MapPut("/{id:guid}", async (Guid id, CampaignDraftRequest request, AppDbContext db, ClaimsPrincipal principal,
            EntitlementService entitlements, CancellationToken ct) =>
        {
            if (await CampaignsRefused(entitlements, ct) is { } refused) return refused;
            var (blocks, errors) = ValidateDraft(request);
            if (errors.Any) return errors.Problem();

            var access = await TeamScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();
            var campaign = await db.EmailCampaigns.FirstOrDefaultAsync(c => c.Id == id, ct);
            if (campaign is null || !access.CoversPerson(campaign.CreatedByUserId))
                return ApiResults.NotFound("Campaign not found.");
            if (campaign.Status is not (CampaignStatus.Draft or CampaignStatus.Failed))
                return ApiResults.Conflict("This campaign has been sent, so its body can no longer change. Duplicate it instead.");

            if (!Enum.TryParse<AudienceKind>(request.Audience, true, out var audience))
                return new FieldErrors().In("audience", request.Audience, RuleSet.CampaignAudiences).Problem();
            if (audience == AudienceKind.Custom && string.IsNullOrWhiteSpace(request.CustomRecipients))
                return new FieldErrors().Required("customRecipients", request.CustomRecipients).Problem();
            if (audience == AudienceKind.Role && !RuleSet.Roles.Contains(request.AudienceRole ?? string.Empty, StringComparer.OrdinalIgnoreCase))
                return new FieldErrors().In("audienceRole", request.AudienceRole, RuleSet.Roles).Problem();
            if (!CampaignAudienceRules.MayUse(principal.FindAll(ClaimTypes.Role).Select(c => c.Value), audience))
                return new FieldErrors().Custom("audience", true,
                        "Your account mails its own enquiries and its own VIPs. Ask an admin to send to everyone.")
                    .Code("audience", "campaign.audience_not_allowed",
                        new Dictionary<string, object?> { ["allowed"] = CampaignAudienceRules.AllowedFor(principal.FindAll(ClaimTypes.Role).Select(c => c.Value)) })
                    .Problem();
            if (await TeamsRefusedAsync(db, access, request.TeamIds, ct) is { } teamsRefused) return teamsRefused;

            campaign.Name = request.Name.Trim();
            campaign.Subject = request.Subject.Trim();
            campaign.Preheader = Blank(request.Preheader);
            campaign.BlocksJson = blocks.Blocks.Count > 0 ? CampaignBlocks.Serialize(blocks.Blocks) : null;
            campaign.HtmlBody = request.HtmlBody ?? string.Empty;
            campaign.TextBody = Blank(request.TextBody);
            campaign.Audience = audience;
            campaign.AudienceRole = audience == AudienceKind.Role ? Blank(request.AudienceRole) : null;
            campaign.CustomRecipients = Blank(request.CustomRecipients);
            campaign.AudienceTeamIds = CampaignTarget.Format(request.TeamIds ?? Array.Empty<Guid>());
            await db.SaveChangesAsync(ct);
            var savedNames = await TeamNamesAsync(db, CampaignTarget.Of(campaign), ct);
            return Results.Ok(ToDto(campaign, savedNames));
        });

        // A test send goes to one address the person typed, through the same sender a campaign uses. On a workspace
        // with no SMTP it lands in the outbox as a real .eml, which is what the composer's "send it to me" does today.
        admin.MapPost("/{id:guid}/test", async (Guid id, CampaignTestRequest request, AppDbContext db,
            IEmailSender sender, IStorageService storage, IOptions<EmailOptions> options, EntitlementService entitlements,
            ClaimsPrincipal principal, CancellationToken ct) =>
        {
            if (await CampaignsRefused(entitlements, ct) is { } refused) return refused;
            var errors = new FieldErrors().Email("to", request.To);
            if (errors.Any) return errors.Problem();

            var access = await TeamScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();
            var campaign = await db.EmailCampaigns.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct);
            if (campaign is null || !access.CoversPerson(campaign.CreatedByUserId))
                return ApiResults.NotFound("Campaign not found.");

            var email = options.Value;
            var composed = await CampaignComposer.ComposeAsync(db, storage, email, campaign,
                CampaignComposer.SampleUnsubscribeUrl(email), ct);

            try
            {
                await sender.SendAsync(new EmailMessage(request.To.Trim(), null, $"[Test] {campaign.Subject}", composed.Html,
                    composed.Text, CampaignComposer.SampleUnsubscribeUrl(email)), ct);
            }
            catch (Exception ex)
            {
                return Results.Problem(title: "The test could not be sent", detail: ex.Message,
                    statusCode: StatusCodes.Status502BadGateway);
            }

            return Results.Ok(new CampaignTestDto(request.To.Trim(), sender.Provider, campaign.Subject, DateTimeOffset.UtcNow));
        })
        .WithName("SendCampaignTest");

        admin.MapPost("/{id:guid}/send", async (Guid id, CampaignSendRequest? request, AppDbContext db, CampaignQueue queue,
            IEmailSender sender, IStorageService storage, IOptions<EmailOptions> options, ClaimsPrincipal principal,
            CancellationToken ct) =>
        {
            var access = await TeamScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();
            var campaign = await db.EmailCampaigns.FirstOrDefaultAsync(c => c.Id == id, ct);
            if (campaign is null || !access.CoversPerson(campaign.CreatedByUserId))
                return ApiResults.NotFound("Campaign not found.");
            if (campaign.Status is CampaignStatus.Sending or CampaignStatus.Queued)
                return ApiResults.Conflict("This campaign is already sending.");
            if (campaign.Status is CampaignStatus.Sent)
                return ApiResults.Conflict("This campaign has already been sent.");

            campaign.Status = CampaignStatus.Queued;
            // The target the send belongs to, recorded now because the send itself runs with no caller to ask. An
            // admin's campaign names its teams, or carries none and reaches the workspace, as it always did; anybody
            // else is held to the team they run, or the one they are on. CampaignTarget is the one place that decides,
            // so the number the composer showed and the list the worker builds come from the same target.
            campaign.AudienceTeamIds = CampaignTarget.Format(await CampaignTarget.ForSendAsync(db, access,
                CampaignTarget.Parse(campaign.AudienceTeamIds), ct));
            await db.SaveChangesAsync(ct);
            await queue.EnqueueAsync(campaign.Id, ct);

            // "Send me a copy" is a copy, not a recipient: the same email, drawn the same way, to the address of the
            // person who pressed send. Nobody joins the audience and the campaign's counts do not move, so a copy can
            // never reach a customer or inflate what the workspace thinks it sent.
            var copyTo = principal.FindFirstValue(ClaimTypes.Email);
            string? copyWarning = null;
            if (request?.CopyToMe == true && !string.IsNullOrWhiteSpace(copyTo))
            {
                try
                {
                    var email = options.Value;
                    var composed = await CampaignComposer.ComposeAsync(db, storage, email, campaign,
                        CampaignComposer.SampleUnsubscribeUrl(email), ct);
                    await sender.SendAsync(new EmailMessage(copyTo.Trim(), null, campaign.Subject, composed.Html,
                        composed.Text, CampaignComposer.SampleUnsubscribeUrl(email)), ct);
                }
                catch (Exception ex)
                {
                    // The campaign is already queued; a failed copy must not read as a failed send.
                    copyWarning = ex.Message;
                }
            }

            return Results.Accepted($"/api/admin/campaigns/{campaign.Id}",
                new { campaign.Id, status = "queued", copyTo = request?.CopyToMe == true ? copyTo : null, copyWarning });
        });

        admin.MapDelete("/{id:guid}", async (Guid id, AppDbContext db, ClaimsPrincipal principal,
            CancellationToken ct) =>
        {
            var access = await TeamScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();
            var campaign = await db.EmailCampaigns.FirstOrDefaultAsync(c => c.Id == id, ct);
            if (campaign is null || !access.CoversPerson(campaign.CreatedByUserId))
                return ApiResults.NotFound("Campaign not found.");
            if (campaign.Status == CampaignStatus.Sending) return ApiResults.Conflict("Cannot delete a campaign while it is sending.");
            db.EmailCampaigns.Remove(campaign);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        return app;
    }

    /// <summary>Campaigns are a plan feature, not a count: the starter plan does not include them at all.</summary>
    private static async Task<IResult?> CampaignsRefused(EntitlementService entitlements, CancellationToken ct)
    {
        var snapshot = await entitlements.SnapshotAsync(ct);
        if (snapshot.AllowsCampaigns) return null;
        return ApiResults.Forbidden(snapshot.IsReadOnly
            ? "This workspace is read only because the subscription is not active."
            : $"Campaigns are not included in the {snapshot.PlanName} plan.");
    }

    private static (CampaignBlocks.Result Blocks, FieldErrors Errors) ValidateDraft(CampaignDraftRequest request)
    {
        var errors = new FieldErrors()
            .Length("name", request.Name, RuleSet.NameMin, RuleSet.NameMax)
            .Length("subject", request.Subject, RuleSet.NameMin, 200)
            .In("audience", request.Audience, RuleSet.CampaignAudiences);

        if (request.Preheader is { Length: > 200 })
            errors.Custom("preheader", true, "preheader must be at most 200 characters.");

        var blocks = CampaignBlocks.Normalize(request.Blocks);
        if (!blocks.Ok) errors.Custom("blocks", true, blocks.Error!);
        if (blocks.Ok && blocks.Blocks.Count == 0 && string.IsNullOrWhiteSpace(request.HtmlBody))
            errors.Custom("blocks", true, "A campaign needs at least one block, or an HTML body.");

        return (blocks, errors);
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static CampaignDto ToDto(EmailCampaign c, IReadOnlyDictionary<Guid, string> teamNames)
    {
        var teams = CampaignTarget.Of(c);
        return new CampaignDto(c.Id, c.Name, c.Subject, c.Preheader,
            c.Audience.ToString().ToLowerInvariant(), c.AudienceRole, c.Status.ToString().ToLowerInvariant(),
            c.TotalCount, c.SentCount, c.FailedCount, c.SkippedCount,
            CampaignBlocks.Parse(c.BlocksJson).Blocks.Count, c.CreatedAt, c.StartedAt, c.CompletedAt, teams,
            teams.Select(id => teamNames.GetValueOrDefault(id, string.Empty)).Where(name => name.Length > 0).ToList(),
            c.StatusReason);
    }

    /// <summary>The names of the teams a set of campaigns names, for the list and the composer's edit view.</summary>
    private static async Task<Dictionary<Guid, string>> TeamNamesAsync(AppDbContext db, IEnumerable<Guid> ids,
        CancellationToken ct)
    {
        var wanted = ids.Distinct().ToList();
        if (wanted.Count == 0) return new Dictionary<Guid, string>();
        return await db.Teams.AsNoTracking().Where(team => wanted.Contains(team.Id))
            .ToDictionaryAsync(team => team.Id, team => team.Name, ct);
    }

    /// <summary>
    /// The teams a campaign names have to be this workspace's own, and only the caller who runs the workspace names
    /// them: a manager's campaign is already his team's, and a broker's is already his book.
    /// </summary>
    private static async Task<IResult?> TeamsRefusedAsync(AppDbContext db, TeamAccess access,
        IReadOnlyList<Guid>? teamIds, CancellationToken ct)
    {
        var named = (teamIds ?? Array.Empty<Guid>()).Distinct().ToList();
        if (named.Count == 0) return null;

        if (!access.SeesAll)
            return new FieldErrors().Custom("teamIds", true,
                    "Your campaign reaches your own team. Ask an admin to write to another team.")
                .Code("teamIds", "campaign.teams_not_allowed")
                .Problem();

        if (named.Count > CampaignTarget.MaxTeams)
            return new FieldErrors().Custom("teamIds", true,
                $"A campaign can be addressed to at most {CampaignTarget.MaxTeams} teams.").Problem();

        var found = await db.Teams.AsNoTracking().Where(team => named.Contains(team.Id))
            .Select(team => team.Id).ToListAsync(ct);
        if (found.Count != named.Count)
            return new FieldErrors().Custom("teamIds", true, "One of those teams is not in this workspace.").Problem();

        return null;
    }
}
