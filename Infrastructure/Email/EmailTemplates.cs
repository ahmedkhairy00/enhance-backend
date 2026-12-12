using System.Net;

namespace Enhance.Api.Infrastructure.Email;

/// <summary>
/// One email layout for everything the platform sends: the same ink header, the same gold rule,
/// the same mark as the site, so an enquiry email looks like it came from the same company.
/// </summary>
public static class EmailTemplates
{
    /// <summary>Set once at startup from Storage:PublicBaseUrl so every caller gets the mark without wiring.</summary>
    public static string LogoUrl { get; set; } = string.Empty;

    /// <summary>
    /// True when this is a picture a mail client can actually fetch: absolute, http or https, and not this machine.
    /// A relative path or a localhost address reaches the reader as a broken image with the alt text in a small box,
    /// which is worse than the wordmark it replaced, so the header falls back instead.
    /// </summary>
    public static bool IsFetchableMark(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        && !uri.IsLoopback
        && !string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The palette every message the platform sends is drawn from. The campaign composer's blocks read these same
    /// constants, so a marketing email cannot drift away from the brand the enquiry emails already carry.
    /// </summary>
    public const string Ink = "#08090C";
    public const string Cream = "#FBF8F2";
    public const string Gold = "#C4973A";
    public const string InkText = "#14161A";
    public const string Muted = "#5A5F68";
    public const string Rule = "#E9E1D3";

    /// <summary>
    /// One layout for every message, with three things a caller may vary: the hidden preheader line the inbox shows
    /// beside the subject, the address line in the footer, and the closing note. A marketing campaign and a scheduled
    /// report look like the same company without either of them owning a second template.
    /// </summary>
    public static string Wrap(string brandName, string heading, string htmlBody, string? unsubscribeUrl, string? addressLine,
        string? preheader = null, string? footerNote = null)
    {
        var brand = WebUtility.HtmlEncode(brandName);
        var unsub = string.IsNullOrWhiteSpace(unsubscribeUrl)
            ? string.Empty
            : $"<p style=\"margin:18px 0 0;font-size:12px;color:{Muted}\">You receive this email because you contacted {brand}. <a href=\"{WebUtility.HtmlEncode(unsubscribeUrl)}\" style=\"color:{Muted}\">Unsubscribe</a>.</p>";

        var mark = !IsFetchableMark(LogoUrl)
            ? $"<div style=\"font-family:Georgia,serif;font-size:22px;letter-spacing:6px;color:{Gold}\">{brand.ToUpperInvariant()}</div>"
            : $@"<img src=""{WebUtility.HtmlEncode(LogoUrl.Trim())}"" width=""40"" height=""40"" alt=""{brand}"" style=""display:block;border:0;outline:none;text-decoration:none"" />";

        // The preheader is hidden in the body, not in a header: it is the line an inbox shows after the subject, and
        // without one the inbox picks whatever text comes first, which is usually a menu item or a stray image.
        var preheaderBlock = string.IsNullOrWhiteSpace(preheader)
            ? string.Empty
            : $"<div style=\"display:none;max-height:0;max-width:0;overflow:hidden;opacity:0;color:transparent;height:0;width:0;font-size:1px;line-height:1px\">{WebUtility.HtmlEncode(preheader)}</div>";
        var closing = WebUtility.HtmlEncode(footerNote ?? $"Sent by {brand}. Replies reach a real advisor.");

        // A body that carries its own headline - a campaign's banner block does - must not be given a second one above
        // it. The subject is already the subject; printing it again as a heading made a sender type it once and see it
        // twice. An empty heading here means the body owns the top of the message.
        var headingRow = string.IsNullOrWhiteSpace(heading)
            ? string.Empty
            : $@"<h1 style=""margin:0 0 18px;font-family:Georgia,'Times New Roman',serif;font-weight:400;font-size:26px;line-height:1.25;color:{InkText}"">{WebUtility.HtmlEncode(heading)}</h1>";

        return $@"<!doctype html>
<html lang=""en""><head><meta charset=""utf-8"" /><meta name=""viewport"" content=""width=device-width,initial-scale=1"" />
<style type=""text/css"">
/* A brochure is read on a phone. Below 600px a unit card stacks: the photograph across the top, then the words,
   then the link. The rules carry !important because the cells also carry inline styles, which win otherwise.
   Clients that ignore media queries - desktop Outlook, some Android mail apps - keep the two-column card, which is
   the layout that was already right on a wide screen. */
@media only screen and (max-width:600px) {{
  .unit-card, .unit-image, .unit-text {{ display:block !important; width:100% !important; max-width:100% !important; }}
  .unit-image {{ padding:0 !important; }}
  .unit-image img {{ width:100% !important; max-width:100% !important; height:auto !important; }}
  .unit-text {{ padding:16px 18px !important; box-sizing:border-box !important; }}
}}
</style>
</head>
<body style=""margin:0;padding:0;background:{Cream};"">
  {preheaderBlock}
  <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""background:{Cream};padding:32px 12px"">
    <tr><td align=""center"">
      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""max-width:600px;background:#ffffff;border:1px solid #E9E1D3"">
        <tr><td style=""background:{Ink};padding:28px 32px"">
          <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0""><tr>
            <td style=""vertical-align:middle"">{mark}</td>
            <td align=""right"" style=""font-family:Helvetica,Arial,sans-serif;font-size:11px;letter-spacing:3px;text-transform:uppercase;color:{Gold};vertical-align:middle"">{brand}</td>
          </tr></table>
        </td></tr>
        <tr><td style=""height:2px;background:{Gold};line-height:2px;font-size:0"">&nbsp;</td></tr>
        <tr><td style=""padding:36px 32px 8px"">
          {headingRow}
          <div style=""font-family:Helvetica,Arial,sans-serif;font-size:15px;line-height:1.7;color:#2C3138"">{htmlBody}</div>
        </td></tr>
        <tr><td style=""padding:24px 32px 32px"">
          <div style=""height:1px;background:#E9E1D3;line-height:1px;font-size:0"">&nbsp;</div>
          <p style=""margin:18px 0 0;font-family:Helvetica,Arial,sans-serif;font-size:12px;letter-spacing:1px;text-transform:uppercase;color:{Gold}"">{brand}</p>
          <p style=""margin:6px 0 0;font-family:Helvetica,Arial,sans-serif;font-size:12px;color:{Muted}"">{WebUtility.HtmlEncode(addressLine ?? "Luxury property, handled properly")}</p>
          {unsub}
        </td></tr>
      </table>
      <p style=""margin:16px 0 0;font-family:Helvetica,Arial,sans-serif;font-size:11px;color:{Muted}"">{closing}</p>
    </td></tr>
  </table>
</body></html>";
    }

    /// <summary>
    /// The plain-text part of a message. Every mail the platform sends carries one: a reader whose client shows text,
    /// or a filter that scores HTML, is reading this, not the tables.
    /// </summary>
    public static string ToPlainText(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return string.Empty;
        var text = System.Text.RegularExpressions.Regex.Replace(html, "<[^>]+>", " ");
        text = WebUtility.HtmlDecode(text);
        return System.Text.RegularExpressions.Regex.Replace(text, "\\s+", " ").Trim();
    }
}
