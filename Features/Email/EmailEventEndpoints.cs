using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Enhance.Api.Features.Email;

/// <summary>
/// The provider's bounce and complaint callbacks. A campaign that reports "sent" while the provider quietly refused
/// half the addresses is worse than one that reports the failures, and a complaint has to reach the suppression list
/// or the next campaign mails the same person again.
///
/// This endpoint is public because the provider is not signed in, so it is gated by a shared key in a header and it is
/// off unless that key is configured. It only ever writes the two states below: it cannot send, and it reads nothing
/// about a person beyond the address the provider already holds.
/// </summary>
public static class EmailEventEndpoints
{
    public sealed record EmailEvent(string? Type, string? Email, Guid? CampaignId);

    public static IEndpointRouteBuilder MapEmailEventEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/public/email/events", async (EmailEvent request, HttpRequest http, AppDbContext db,
            IOptions<EmailOptions> options, ILoggerFactory logs, CancellationToken ct) =>
        {
            var log = logs.CreateLogger("EmailEvents");
            var key = options.Value.EventsKey;
            if (string.IsNullOrWhiteSpace(key))
                return Results.NotFound();

            var given = http.Headers["X-Email-Event-Key"].ToString();
            if (!string.Equals(given, key, StringComparison.Ordinal))
            {
                log.LogWarning("An email event arrived with the wrong key");
                return Results.Unauthorized();
            }

            var address = request.Email?.Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(address) || !address.Contains('@'))
                return Results.BadRequest(new { error = "An email address is required." });

            var type = (request.Type ?? string.Empty).Trim().ToLowerInvariant();
            var hard = type is "bounce" or "failed" or "complaint" or "spam";
            if (!hard && type is not ("delivered" or "open" or "click"))
                return Results.BadRequest(new { error = "Unknown event type." });

            if (type is "open" or "click" or "delivered")
            {
                // Nothing to record yet: the campaign counts what it sent, and a delivery receipt does not change it.
                return Results.Ok(new { ignored = type });
            }

            var recipients = await db.EmailRecipients
                .Where(r => r.Email.ToLower() == address)
                .Where(r => request.CampaignId == null || r.CampaignId == request.CampaignId)
                .ToListAsync(ct);

            foreach (var recipient in recipients)
            {
                recipient.Status = type is "complaint" or "spam" ? RecipientStatus.Skipped : RecipientStatus.Failed;
                recipient.Error = type is "complaint" or "spam"
                    ? "The recipient marked this as spam."
                    : "The provider reported the address as undeliverable.";
            }

            // A complaint is the strongest signal there is, and a hard bounce means the address does not exist. Both
            // suppress: the next campaign skips the address instead of mailing it again.
            var already = await db.EmailSuppressions.AnyAsync(s => s.Email.ToLower() == address, ct);
            if (!already)
            {
                db.EmailSuppressions.Add(new EmailSuppression
                {
                    Email = address,
                    Reason = type is "complaint" or "spam" ? "Complaint" : "Bounce"
                });
            }

            await db.SaveChangesAsync(ct);
            log.LogInformation("Email event {Type} recorded for {Address}", type, address);
            return Results.Ok(new { recorded = type, recipients = recipients.Count });
        });

        return app;
    }
}
