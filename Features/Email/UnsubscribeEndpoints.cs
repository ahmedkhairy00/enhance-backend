using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Email;

/// <summary>
/// The unsubscribe link every campaign email carries. It has to be public: the person clicking it is not
/// signed in, and the random token in the URL is what identifies them. The recipient row is the source of
/// truth for which workspace the address belongs to, so the suppression is written with that workspace
/// whether or not the request resolved one, and nothing outside that row is read.
/// </summary>
public static class UnsubscribeEndpoints
{
    public static IEndpointRouteBuilder MapUnsubscribeEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/public/unsubscribe", async (string? token, HttpContext http, AppDbContext db, ILoggerFactory logs, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(token) || token.Length > 64)
                return Page(http, "That link is not valid",
                    "If you keep receiving our email, reply to it and we will remove you.");

            // Every test send carries this token, so the person who opens it is the sender looking at their own
            // message. Telling them their link did not work is a lie about a page that is working exactly as built.
            if (string.Equals(token, "preview", StringComparison.OrdinalIgnoreCase))
                return Page(http, "This was a test message",
                    "There is no subscription behind it, so nothing has changed. Every real recipient gets a link of their own.");

            var recipient = await db.EmailRecipients.IgnoreQueryFilters()
                .AsNoTracking()
                .FirstOrDefaultAsync(r => r.UnsubscribeToken == token, ct);
            if (recipient is null)
                return Page(http, "That link is not valid",
                    "If you keep receiving our email, reply to it and we will remove you.");

            var email = recipient.Email.Trim().ToLowerInvariant();
            var already = await db.EmailSuppressions.IgnoreQueryFilters()
                .AnyAsync(s => s.TenantId == recipient.TenantId && s.Email.ToLower() == email, ct);
            if (!already)
            {
                db.EmailSuppressions.Add(new EmailSuppression
                {
                    TenantId = recipient.TenantId,
                    Email = email,
                    Reason = "Unsubscribed from a campaign"
                });
                await db.SaveChangesAsync(ct);
                logs.CreateLogger(typeof(UnsubscribeEndpoints)).LogInformation(
                    "Unsubscribed {Email} in tenant {TenantId}", email, recipient.TenantId);
            }

            return Page(http, "You are unsubscribed", $"{email} will not receive further campaigns from us.");
        })
        .AllowAnonymous()
        .WithTags("Email")
        .WithName("Unsubscribe");

        return app;
    }

    /// <summary>
    /// The page a reader lands on. It always answers 200: the page exists and it explains itself, and a 404 makes a
    /// link checker, a preview pane or a browser treat a working page as a broken address.
    /// </summary>
    private static IResult Page(HttpContext http, string heading, string message)
    {
        // The site's own policy is `default-src 'none'`, which is right for JSON and wrong for this page: it strips
        // every inline style, so a reader following an unsubscribe link lands on unstyled text that looks broken.
        // This one response allows its own styles and nothing else.
        http.Response.Headers["Content-Security-Policy"] =
            "default-src 'none'; style-src 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'";
        return Results.Content($"""
        <!doctype html>
        <html lang="en">
        <head>
          <meta charset="utf-8">
          <meta name="viewport" content="width=device-width,initial-scale=1">
          <title>{System.Net.WebUtility.HtmlEncode(heading)}</title>
        </head>
        <body style="margin:0;padding:48px 20px;font-family:system-ui,-apple-system,'Segoe UI',Roboto,sans-serif;background:#f5f6f8;color:#1b1f24">
          <div style="max-width:520px;margin:0 auto;background:#ffffff;border-radius:14px;padding:32px;border:1px solid #e6e8eb">
            <h1 style="margin:0 0 12px;font-size:20px;font-weight:600">{System.Net.WebUtility.HtmlEncode(heading)}</h1>
            <p style="margin:0;font-size:15px;line-height:1.55;color:#4b525b">{System.Net.WebUtility.HtmlEncode(message)}</p>
          </div>
        </body>
        </html>
        """, "text/html; charset=utf-8", statusCode: StatusCodes.Status200OK);
    }
}
