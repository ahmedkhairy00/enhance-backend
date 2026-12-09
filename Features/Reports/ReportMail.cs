using System.Net;
using System.Text;
using Enhance.Api.Infrastructure.Email;

namespace Enhance.Api.Features.Reports;

/// <summary>
/// The report as an email. It is the same layout every other message from the platform uses, with the numbers in it:
/// the inbox a manager opens on the 1st should look like the inbox that carries an enquiry, not like a system alert.
/// </summary>
public static class ReportMail
{
    private const string BodyFont = "Helvetica,Arial,sans-serif";
    private const string HeadFont = "Georgia,'Times New Roman',serif";

    public static (string Html, string Text) Render(PeriodReport report, string brand)
    {
        var html = new StringBuilder();

        html.Append($@"<p style=""margin:0 0 18px;font-family:{BodyFont};font-size:15px;line-height:1.7;color:#2C3138"">
The numbers for <strong>{WebUtility.HtmlEncode(report.Range)}</strong>, read from {WebUtility.HtmlEncode(report.Workspace)} this morning.</p>");

        html.Append(Table("This period", new[]
        {
            ("Enquiries received", report.NewEnquiries.ToString("N0")),
            ("Deals closed", report.ClosedInPeriod.ToString("N0")),
            ("Close rate", $"{report.CloseRate:0.#}%"),
            ("Contracts signed", report.SignedContracts.ToString("N0")),
            ("Signed value", report.SignedValue),
            ("Units published", report.PublishedUnits.ToString("N0")),
            ("Available pipeline", report.PipelineValue)
        }));

        html.Append($@"<p style=""margin:0 0 22px;font-family:{BodyFont};font-size:13px;line-height:1.7;color:{EmailTemplates.Muted}"">
Against the period before: {report.PreviousNewEnquiries:N0} enquiries, {report.PreviousSignedContracts:N0} contracts, {WebUtility.HtmlEncode(report.PreviousSignedValue)} signed.</p>");

        if (report.Team.Count > 0) html.Append(People("The team", report.Team, "Person"));
        if (report.Projects.Count > 0) html.Append(People("By project", report.Projects, "Project"));
        if (report.Units.Count > 0) html.Append(People("Most wanted units", report.Units, "Unit"));

        var text = new StringBuilder();
        text.AppendLine($"{report.Workspace} · {report.PeriodLabel}");
        text.AppendLine(report.Range);
        text.AppendLine();
        text.AppendLine($"Enquiries received: {report.NewEnquiries}");
        text.AppendLine($"Deals closed: {report.ClosedInPeriod}");
        text.AppendLine($"Close rate: {report.CloseRate:0.#}%");
        text.AppendLine($"Contracts signed: {report.SignedContracts}");
        text.AppendLine($"Signed value: {report.SignedValue}");
        text.AppendLine($"Units published: {report.PublishedUnits}");
        text.AppendLine($"Available pipeline: {report.PipelineValue}");
        text.AppendLine();
        text.AppendLine($"Previous period: {report.PreviousNewEnquiries} enquiries, {report.PreviousSignedContracts} contracts, {report.PreviousSignedValue} signed.");
        foreach (var line in report.Team)
            text.AppendLine($"{line.Name}: {line.Enquiries} enquiries, {line.Closed} closed, {line.Value}");
        foreach (var line in report.Projects)
            text.AppendLine($"Project {line.Name}: {line.Enquiries} enquiries, {line.Closed} closed");
        foreach (var line in report.Units)
            text.AppendLine($"Unit {line.Name}: {line.Enquiries} enquiries, {line.Closed} closed");

        var htmlMail = EmailTemplates.Wrap(brand, $"{report.PeriodLabel}", html.ToString(), null, null, null,
            "Sent automatically to the people a workspace admin allows. That switch is on the permissions screen.");
        return (htmlMail, text.ToString().Trim());
    }

    private static string Table(string title, IReadOnlyList<(string Label, string Value)> rows)
    {
        var html = new StringBuilder();
        html.Append($@"<table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""border-collapse:collapse;margin:0 0 22px"">
  <tr><td colspan=""2"" style=""padding:0 0 10px;font-family:{BodyFont};font-size:11px;letter-spacing:2px;text-transform:uppercase;color:{EmailTemplates.Gold}"">{WebUtility.HtmlEncode(title)}</td></tr>");
        foreach (var (label, value) in rows)
        {
            html.Append($@"<tr>
    <td style=""padding:9px 0;border-bottom:1px solid {EmailTemplates.Rule};font-family:{BodyFont};font-size:14px;color:#2C3138"">{WebUtility.HtmlEncode(label)}</td>
    <td align=""right"" style=""padding:9px 0;border-bottom:1px solid {EmailTemplates.Rule};font-family:{HeadFont};font-size:16px;color:{EmailTemplates.InkText}"">{WebUtility.HtmlEncode(value)}</td>
  </tr>");
        }
        html.Append("</table>");
        return html.ToString();
    }

    private static string People(string title, IReadOnlyList<ReportLine> lines, string firstColumn)
    {
        var html = new StringBuilder();
        html.Append($@"<table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""border-collapse:collapse;margin:0 0 22px"">
  <tr><td colspan=""4"" style=""padding:0 0 10px;font-family:{BodyFont};font-size:11px;letter-spacing:2px;text-transform:uppercase;color:{EmailTemplates.Gold}"">{WebUtility.HtmlEncode(title)}</td></tr>
  <tr>
    <td style=""padding:0 0 8px;font-family:{BodyFont};font-size:11px;color:{EmailTemplates.Muted}"">{WebUtility.HtmlEncode(firstColumn)}</td>
    <td align=""right"" style=""padding:0 0 8px;font-family:{BodyFont};font-size:11px;color:{EmailTemplates.Muted}"">Enquiries</td>
    <td align=""right"" style=""padding:0 0 8px;font-family:{BodyFont};font-size:11px;color:{EmailTemplates.Muted}"">Closed</td>
    <td align=""right"" style=""padding:0 0 8px;font-family:{BodyFont};font-size:11px;color:{EmailTemplates.Muted}"">Signed</td>
  </tr>");

        foreach (var line in lines)
        {
            html.Append($@"<tr>
    <td style=""padding:8px 0;border-top:1px solid {EmailTemplates.Rule};font-family:{BodyFont};font-size:13px;color:#2C3138"">{WebUtility.HtmlEncode(line.Name)}</td>
    <td align=""right"" style=""padding:8px 0;border-top:1px solid {EmailTemplates.Rule};font-family:{BodyFont};font-size:13px;color:{EmailTemplates.InkText}"">{line.Enquiries}</td>
    <td align=""right"" style=""padding:8px 0;border-top:1px solid {EmailTemplates.Rule};font-family:{BodyFont};font-size:13px;color:{EmailTemplates.InkText}"">{line.Closed}</td>
    <td align=""right"" style=""padding:8px 0;border-top:1px solid {EmailTemplates.Rule};font-family:{BodyFont};font-size:13px;color:{EmailTemplates.InkText}"">{WebUtility.HtmlEncode(line.Value)}</td>
  </tr>");
        }

        html.Append("</table>");
        return html.ToString();
    }
}
