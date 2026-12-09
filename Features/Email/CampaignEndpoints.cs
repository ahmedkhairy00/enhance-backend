using System.Security.Claims;
using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Enhance.Api.Infrastructure.Email;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Email;

public sealed record CampaignDto(Guid Id, string Name, string Subject, string Audience, string Status, int TotalCount,
    int SentCount, int FailedCount, int SkippedCount, DateTimeOffset CreatedAt, DateTimeOffset? StartedAt, DateTimeOffset? CompletedAt);

public sealed record CampaignDetailDto(Guid Id, string Name, string Subject, string HtmlBody, string? TextBody, string Audience,
    string Status, int TotalCount, int SentCount, int FailedCount, int SkippedCount, DateTimeOffset CreatedAt,
    IReadOnlyList<CampaignRecipientDto> Recipients);

public sealed record CampaignRecipientDto(string Email, string? Name, string Status, DateTimeOffset? SentAt, string? Error);

public sealed record CreateCampaignRequest(string Name, string Subject, string HtmlBody, string? TextBody, string Audience,
    string? CustomRecipients);

public static class CampaignEndpoints
{
    public static IEndpointRouteBuilder MapCampaignEndpoints(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/admin/campaigns").WithTags("Admin: Campaigns").RequireAuthorization("Admin")
            .AddEndpointFilter(Enhance.Api.Features.Permissions.ComponentGuard.Require("admin.campaigns"));

        admin.MapGet("/", async (AppDbContext db, CancellationToken ct, int page = 1, int pageSize = 20) =>
        {
            var (currentPage, size, skip) = Paging.Normalize(page, pageSize);
            var total = await db.EmailCampaigns.CountAsync(ct);
            var items = await db.EmailCampaigns.AsNoTracking().OrderByDescending(c => c.CreatedAt).Skip(skip).Take(size).ToListAsync(ct);
            return Results.Ok(new PagedResult<CampaignDto>(items.Select(ToDto).ToList(), currentPage, size, total));
        });

        admin.MapGet("/{id:guid}", async (Guid id, AppDbContext db, CancellationToken ct) =>
        {
            var campaign = await db.EmailCampaigns.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct);
            if (campaign is null) return ApiResults.NotFound("Campaign not found.");
            var recipients = await db.EmailRecipients.AsNoTracking()
                .Where(r => r.CampaignId == id)
                .OrderBy(r => r.Status).ThenBy(r => r.Email)
                .Take(500)
                .Select(r => new CampaignRecipientDto(r.Email, r.Name, r.Status.ToString().ToLowerInvariant(), r.SentAt, r.Error))
                .ToListAsync(ct);

            return Results.Ok(new CampaignDetailDto(campaign.Id, campaign.Name, campaign.Subject, campaign.HtmlBody,
                campaign.TextBody, campaign.Audience.ToString().ToLowerInvariant(), campaign.Status.ToString().ToLowerInvariant(),
                campaign.TotalCount, campaign.SentCount, campaign.FailedCount, campaign.SkippedCount, campaign.CreatedAt, recipients));
        });

        admin.MapPost("/", async (CreateCampaignRequest request, AppDbContext db, ClaimsPrincipal principal,
            Enhance.Api.Infrastructure.Subscriptions.EntitlementService entitlements, CancellationToken ct) =>
        {
            // Campaigns are a plan feature, not a count: the starter plan does not include them at all.
            var snapshot = await entitlements.SnapshotAsync(ct);
            if (!snapshot.AllowsCampaigns)
                return ApiResults.Forbidden(snapshot.IsReadOnly
                    ? "This workspace is read only because the subscription is not active."
                    : $"Campaigns are not included in the {snapshot.PlanName} plan.");
            var errors = new FieldErrors()
                .Length("name", request.Name, RuleSet.NameMin, RuleSet.NameMax)
                .Length("subject", request.Subject, RuleSet.NameMin, 200)
                .Required("htmlBody", request.HtmlBody)
                .In("audience", request.Audience, RuleSet.CampaignAudiences);
            if (errors.Any) return errors.Problem();
            if (!Enum.TryParse<AudienceKind>(request.Audience, true, out var audience))
                return new FieldErrors().In("audience", request.Audience, RuleSet.CampaignAudiences).Problem();
            if (audience == AudienceKind.Custom && string.IsNullOrWhiteSpace(request.CustomRecipients))
                return new FieldErrors().Required("customRecipients", request.CustomRecipients).Problem();

            var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!Guid.TryParse(userId, out var createdBy)) return ApiResults.Unauthorized();

            var campaign = new EmailCampaign
            {
                Name = request.Name.Trim(),
                Subject = request.Subject.Trim(),
                HtmlBody = request.HtmlBody,
                TextBody = request.TextBody,
                Audience = audience,
                CustomRecipients = request.CustomRecipients,
                CreatedByUserId = createdBy,
                Status = CampaignStatus.Draft
            };
            db.EmailCampaigns.Add(campaign);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/admin/campaigns/{campaign.Id}", ToDto(campaign));
        });

        admin.MapPost("/{id:guid}/send", async (Guid id, AppDbContext db, CampaignQueue queue, CancellationToken ct) =>
        {
            var campaign = await db.EmailCampaigns.FirstOrDefaultAsync(c => c.Id == id, ct);
            if (campaign is null) return ApiResults.NotFound("Campaign not found.");
            if (campaign.Status is CampaignStatus.Sending or CampaignStatus.Queued)
                return ApiResults.Conflict("This campaign is already sending.");
            if (campaign.Status is CampaignStatus.Sent)
                return ApiResults.Conflict("This campaign has already been sent.");

            campaign.Status = CampaignStatus.Queued;
            await db.SaveChangesAsync(ct);
            await queue.EnqueueAsync(campaign.Id, ct);
            return Results.Accepted($"/api/admin/campaigns/{campaign.Id}", new { campaign.Id, status = "queued" });
        });

        admin.MapDelete("/{id:guid}", async (Guid id, AppDbContext db, CancellationToken ct) =>
        {
            var campaign = await db.EmailCampaigns.FirstOrDefaultAsync(c => c.Id == id, ct);
            if (campaign is null) return ApiResults.NotFound("Campaign not found.");
            if (campaign.Status == CampaignStatus.Sending) return ApiResults.Conflict("Cannot delete a campaign while it is sending.");
            db.EmailCampaigns.Remove(campaign);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        return app;
    }

    private static CampaignDto ToDto(EmailCampaign c) => new(c.Id, c.Name, c.Subject,
        c.Audience.ToString().ToLowerInvariant(), c.Status.ToString().ToLowerInvariant(),
        c.TotalCount, c.SentCount, c.FailedCount, c.SkippedCount, c.CreatedAt, c.StartedAt, c.CompletedAt);
}
