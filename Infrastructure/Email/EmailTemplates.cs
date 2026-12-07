using System.Net;

namespace Enhance.Api.Infrastructure.Email;

public static class EmailTemplates
{
    public static string Wrap(string brandName, string heading, string htmlBody, string? unsubscribeUrl, string? addressLine)
    {
        var unsub = string.IsNullOrWhiteSpace(unsubscribeUrl)
            ? string.Empty
            : $"<p style=\"margin:16px 0 0;font-size:12px;color:#8a8f98\">You receive this email because you contacted {WebUtility.HtmlEncode(brandName)}. <a href=\"{WebUtility.HtmlEncode(unsubscribeUrl)}\" style=\"color:#8a8f98\">Unsubscribe</a>.</p>";

        return $@"<!doctype html>
<html><body style=""margin:0;padding:0;background:#f4f1ea;font-family:Arial,Helvetica,sans-serif;color:#14161a"">
  <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""background:#f4f1ea;padding:24px 12px"">
    <tr><td align=""center"">
      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""max-width:600px;background:#ffffff;border:1px solid #e3ded2"">
        <tr><td style=""padding:28px 32px;border-bottom:1px solid #e3ded2"">
          <div style=""font-size:12px;letter-spacing:3px;text-transform:uppercase;color:#8a6a1f"">{WebUtility.HtmlEncode(brandName)}</div>
        </td></tr>
        <tr><td style=""padding:32px"">
          <h1 style=""margin:0 0 16px;font-size:22px;line-height:1.3;color:#14161a"">{WebUtility.HtmlEncode(heading)}</h1>
          <div style=""font-size:15px;line-height:1.65;color:#2c3138"">{htmlBody}</div>
        </td></tr>
        <tr><td style=""padding:20px 32px;border-top:1px solid #e3ded2;font-size:12px;color:#8a8f98"">
          {WebUtility.HtmlEncode(brandName)}{(string.IsNullOrWhiteSpace(addressLine) ? string.Empty : " - " + WebUtility.HtmlEncode(addressLine))}
          {unsub}
        </td></tr>
      </table>
    </td></tr>
  </table>
</body></html>";
    }
}
