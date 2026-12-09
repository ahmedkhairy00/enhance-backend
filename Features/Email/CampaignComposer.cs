using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Infrastructure;
using Enhance.Api.Infrastructure.Email;
using Enhance.Api.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Email;

/// <summary>The body of a campaign, in both parts an inbox receives, before it is wrapped for one recipient.</summary>
public sealed record ComposedBody(string Html, string Text, int BlockCount, bool UsesBlocks);

/// <summary>The email a campaign becomes, wrapped and ready to send to one address.</summary>
public sealed record ComposedCampaign(string Html, string Text, int BlockCount, bool UsesBlocks);

/// <summary>
/// Composes a campaign exactly once, for every caller that needs the result: the preview in the composer, the test
/// send, and the worker that sends to the list. If these ever diverged, the screen would be showing one email and the
/// recipient receiving another, which is the failure this class exists to make impossible.
/// </summary>
public static class CampaignComposer
{
    public static async Task<string> BrandAsync(AppDbContext db, CancellationToken ct) =>
        await db.SiteSettings.AsNoTracking().Where(s => s.Key == "brand.name").Select(s => s.Value).FirstOrDefaultAsync(ct)
        ?? "Enhance";

    /// <summary>A real unsubscribe link shape, with a token that is not anybody's, for a preview or a test send.</summary>
    public static string SampleUnsubscribeUrl(EmailOptions options) =>
        $"{options.PublicApiUrl.TrimEnd('/')}/api/public/unsubscribe?token=preview";

    /// <summary>
    /// The campaign body, drawn once. The worker calls this once per campaign and wraps the result per recipient, so a
    /// thousand recipients do not mean a thousand renders of the same blocks.
    /// </summary>
    public static async Task<ComposedBody> ComposeBodyAsync(AppDbContext db, IStorageService storage, EmailOptions options,
        IReadOnlyList<CampaignBlock> blocks, string? htmlBody, string? textBody, CancellationToken ct)
    {
        if (blocks.Count > 0)
        {
            var rendered = await CampaignBlockRenderer.RenderAsync(db, storage, options, blocks, ct);
            return new ComposedBody(rendered.Html, string.IsNullOrWhiteSpace(textBody) ? rendered.Text : textBody!,
                blocks.Count, true);
        }

        var html = htmlBody ?? string.Empty;
        return new ComposedBody(html, string.IsNullOrWhiteSpace(textBody) ? EmailTemplates.ToPlainText(html) : textBody!,
            0, false);
    }

    public static Task<ComposedBody> ComposeBodyAsync(AppDbContext db, IStorageService storage, EmailOptions options,
        EmailCampaign campaign, CancellationToken ct) =>
        ComposeBodyAsync(db, storage, options, CampaignBlocks.Parse(campaign.BlocksJson).Blocks, campaign.HtmlBody,
            campaign.TextBody, ct);

    /// <summary>
    /// What the layout prints above the body. A body built from blocks carries its own headline in its banner, so the
    /// subject is not printed a second time above it; a body that is one HTML string has no headline of its own, and
    /// the subject is the only thing that can name it.
    /// </summary>
    private static string Heading(string subject, ComposedBody body) => body.UsesBlocks ? string.Empty : subject;

    /// <summary>One message, wrapped in the platform layout for one recipient's unsubscribe link.</summary>
    public static string Wrap(string brand, string subject, string? preheader, ComposedBody body, string? unsubscribeUrl) =>
        EmailTemplates.Wrap(brand, subject, body.Html, unsubscribeUrl, null, preheader);

    public static async Task<ComposedCampaign> ComposeAsync(AppDbContext db, IStorageService storage, EmailOptions options,
        EmailCampaign campaign, string? unsubscribeUrl, CancellationToken ct)
    {
        var brand = await BrandAsync(db, ct);
        var body = await ComposeBodyAsync(db, storage, options, campaign, ct);
        return new ComposedCampaign(Wrap(brand, Heading(campaign.Subject, body), campaign.Preheader, body, unsubscribeUrl),
            body.Text, body.BlockCount, body.UsesBlocks);
    }

    public static async Task<ComposedCampaign> ComposeAsync(AppDbContext db, IStorageService storage, EmailOptions options,
        string brand, string subject, string? preheader, IReadOnlyList<CampaignBlock> blocks, string? htmlBody, string? textBody,
        string? unsubscribeUrl, CancellationToken ct)
    {
        var body = await ComposeBodyAsync(db, storage, options, blocks, htmlBody, textBody, ct);
        return new ComposedCampaign(Wrap(brand, Heading(subject, body), preheader, body, unsubscribeUrl), body.Text,
            body.BlockCount, body.UsesBlocks);
    }
}
