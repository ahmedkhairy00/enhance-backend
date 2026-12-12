using System.Net;
using System.Text;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Infrastructure;
using Enhance.Api.Infrastructure.Email;
using Enhance.Api.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Email;

/// <summary>
/// Turns a block document into the HTML an inbox receives. This is the only renderer in the product: the live preview
/// in the composer calls it, the test send calls it, and the worker that sends the campaign calls it, so what the
/// person looking at the screen sees cannot be a drawing of something the recipient will not get.
///
/// Everything here is table markup with inline styles, because that is what survives Outlook, Gmail and a phone. No
/// classes, no external stylesheet, no web font, no float: the palette comes from <see cref="EmailTemplates"/>, which
/// is the same palette the enquiry emails already use.
/// </summary>
public static class CampaignBlockRenderer
{
    private const string BodyFont = "Helvetica,Arial,sans-serif";
    private const string HeadFont = "Georgia,'Times New Roman',serif";

    public sealed record Rendered(string Html, string Text);

    private sealed record ListingView(string Title, string Place, string Price, string Facts, string Url, string? ImageUrl);

    private sealed record ProjectView(string Name, string Place, string Facts, string Url, string? ImageUrl);

    public static async Task<Rendered> RenderAsync(AppDbContext db, IStorageService storage, EmailOptions options,
        IReadOnlyList<CampaignBlock> blocks, CancellationToken ct)
    {
        var listings = await ResolveListingsAsync(db, storage, options, blocks, ct);
        var projects = await ResolveProjectsAsync(db, storage, options, blocks, ct);

        var html = new StringBuilder();
        var text = new StringBuilder();
        foreach (var block in blocks)
        {
            switch (block.Type)
            {
                case CampaignBlocks.Hero: html.Append(Hero(block)); Text(text, block.Title); Text(text, block.Text); break;
                case CampaignBlocks.Heading: html.Append(Heading(block)); Text(text, block.Title); break;
                case CampaignBlocks.Text: html.Append(Paragraphs(block.Text)); Text(text, block.Text); break;
                case CampaignBlocks.Quote: html.Append(Quote(block)); Text(text, $"\"{block.Text}\""); break;
                case CampaignBlocks.Image: html.Append(Image(block)); Text(text, block.Text); break;
                case CampaignBlocks.Video:
                    html.Append(Video(block));
                    Text(text, block.Title ?? "Watch the film");
                    Text(text, block.Url);
                    break;
                case CampaignBlocks.Button: html.Append(Button(block)); Text(text, $"{block.Title}: {block.Url}"); break;
                case CampaignBlocks.Divider: html.Append(Rule()); break;
                case CampaignBlocks.Spacer: html.Append(Spacer()); break;
                case CampaignBlocks.Listing when block.PropertyId is { } id && listings.TryGetValue(id, out var listing):
                    html.Append(Listing(listing));
                    Text(text, $"{listing.Title} - {listing.Place} - {listing.Price}");
                    Text(text, listing.Url);
                    break;
                case CampaignBlocks.Project when block.ProjectId is { } projectId && projects.TryGetValue(projectId, out var project):
                    html.Append(ProjectCard(project));
                    Text(text, $"{project.Name} - {project.Place}");
                    Text(text, project.Facts);
                    Text(text, project.Url);
                    break;
            }
        }

        return new Rendered(html.ToString(), text.ToString().Trim());
    }

    private static void Text(StringBuilder text, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        text.AppendLine(value.Trim());
        text.AppendLine();
    }

    private static string Hero(CampaignBlock block)
    {
        var image = CampaignBlocks.IsWebUrl(block.ImageUrl)
            ? $@"<tr><td><img src=""{WebUtility.HtmlEncode(block.ImageUrl)}"" alt=""{WebUtility.HtmlEncode(block.Alt ?? string.Empty)}"" width=""536"" style=""display:block;width:100%;max-width:536px;height:auto;border:0;outline:none;text-decoration:none"" /></td></tr>"
            : string.Empty;

        var line = string.IsNullOrWhiteSpace(block.Text)
            ? string.Empty
            : $@"<p style=""margin:10px 0 0;font-family:{BodyFont};font-size:15px;line-height:1.7;color:#D9D4CB"">{WebUtility.HtmlEncode(block.Text)}</p>";

        return $@"<table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""background:{EmailTemplates.Ink};border-collapse:collapse;margin:0 0 24px"">
  {image}
  <tr><td style=""padding:26px 28px 30px"">
    <div style=""height:2px;width:52px;background:{EmailTemplates.Gold};line-height:2px;font-size:0;margin:0 0 18px"">&nbsp;</div>
    <h2 style=""margin:0;font-family:{HeadFont};font-weight:400;font-size:26px;line-height:1.25;color:{EmailTemplates.Cream}"">{WebUtility.HtmlEncode(block.Title ?? string.Empty)}</h2>
    {line}
  </td></tr>
</table>";
    }

    private static string Heading(CampaignBlock block) =>
        $@"<h2 style=""margin:0 0 14px;font-family:{HeadFont};font-weight:400;font-size:22px;line-height:1.3;color:{EmailTemplates.InkText}"">{WebUtility.HtmlEncode(block.Title ?? string.Empty)}</h2>";

    private static string Paragraphs(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var paragraphs = value.Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
        var html = new StringBuilder();
        foreach (var paragraph in paragraphs)
        {
            var body = WebUtility.HtmlEncode(paragraph.Trim()).Replace("\n", "<br />");
            html.Append($@"<p style=""margin:0 0 14px;font-family:{BodyFont};font-size:15px;line-height:1.7;color:#2C3138"">{body}</p>");
        }
        return html.ToString();
    }

    private static string Quote(CampaignBlock block) =>
        $@"<table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""margin:0 0 18px""><tr>
  <td width=""3"" style=""background:{EmailTemplates.Gold};line-height:1px;font-size:0"">&nbsp;</td>
  <td style=""padding:2px 0 2px 16px;font-family:{HeadFont};font-style:italic;font-size:17px;line-height:1.6;color:{EmailTemplates.InkText}"">{WebUtility.HtmlEncode(block.Text ?? string.Empty)}</td>
</tr></table>";

    private static string Image(CampaignBlock block)
    {
        if (!CampaignBlocks.IsWebUrl(block.ImageUrl)) return string.Empty;
        var caption = string.IsNullOrWhiteSpace(block.Text)
            ? string.Empty
            : $@"<p style=""margin:8px 0 0;font-family:{BodyFont};font-size:12px;line-height:1.6;color:{EmailTemplates.Muted}"">{WebUtility.HtmlEncode(block.Text)}</p>";
        return $@"<table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""margin:0 0 20px""><tr><td>
  <img src=""{WebUtility.HtmlEncode(block.ImageUrl)}"" alt=""{WebUtility.HtmlEncode(block.Alt ?? string.Empty)}"" width=""536"" style=""display:block;width:100%;max-width:536px;height:auto;border:0;outline:none;text-decoration:none"" />
  {caption}
</td></tr></table>";
    }

    /// <summary>
    /// A film, as an email can hold one: the cover picture and a button that opens it in the browser. No inbox plays a
    /// video inline, and a block that looked like it did would be a lie the sender only discovers after the send.
    /// </summary>
    private static string Video(CampaignBlock block)
    {
        if (!CampaignBlocks.IsWebUrl(block.ImageUrl) || !CampaignBlocks.IsWebUrl(block.Url)) return string.Empty;
        var label = string.IsNullOrWhiteSpace(block.Title) ? "Watch the film" : block.Title;

        return $@"<table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""margin:0 0 22px""><tr><td>
  <a href=""{WebUtility.HtmlEncode(block.Url)}"" style=""text-decoration:none"">
    <img src=""{WebUtility.HtmlEncode(block.ImageUrl)}"" alt=""{WebUtility.HtmlEncode(block.Alt ?? label)}"" width=""536"" style=""display:block;width:100%;max-width:536px;height:auto;border:0;outline:none;text-decoration:none"" />
  </a>
  <table role=""presentation"" cellpadding=""0"" cellspacing=""0"" style=""margin:12px 0 0""><tr>
    <td style=""background:{EmailTemplates.Gold}"">
      <a href=""{WebUtility.HtmlEncode(block.Url)}"" style=""display:inline-block;padding:12px 22px;font-family:{BodyFont};font-size:13px;letter-spacing:1.5px;text-transform:uppercase;color:#FFFFFF;text-decoration:none"">&#9654;&nbsp; {WebUtility.HtmlEncode(label)}</a>
    </td>
  </tr></table>
  <p style=""margin:8px 0 0;font-family:{BodyFont};font-size:12px;line-height:1.6;color:{EmailTemplates.Muted}"">The film opens in your browser.</p>
</td></tr></table>";
    }

    private static string Button(CampaignBlock block)
    {
        if (!CampaignBlocks.IsWebUrl(block.Url) && !block.Url!.TrimStart().StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)
            && !block.Url!.TrimStart().StartsWith("tel:", StringComparison.OrdinalIgnoreCase)) return string.Empty;

        return $@"<table role=""presentation"" cellpadding=""0"" cellspacing=""0"" style=""margin:0 0 22px""><tr>
  <td style=""background:{EmailTemplates.Gold}"">
    <a href=""{WebUtility.HtmlEncode(block.Url)}"" style=""display:inline-block;padding:14px 26px;font-family:{BodyFont};font-size:13px;letter-spacing:1.5px;text-transform:uppercase;color:#FFFFFF;text-decoration:none"">{WebUtility.HtmlEncode(block.Title ?? string.Empty)}</a>
  </td>
</tr></table>";
    }

    private static string Rule() =>
        $@"<div style=""height:1px;background:{EmailTemplates.Rule};line-height:1px;font-size:0;margin:6px 0 22px"">&nbsp;</div>";

    private static string Spacer() =>
        @"<div style=""height:24px;line-height:24px;font-size:0"">&nbsp;</div>";

    private static string Listing(ListingView listing)
    {
        var image = listing.ImageUrl is null
            ? string.Empty
            : $@"<td class=""unit-image"" width=""176"" style=""vertical-align:top;padding:0""><img src=""{WebUtility.HtmlEncode(listing.ImageUrl)}"" alt=""{WebUtility.HtmlEncode(listing.Title)}"" width=""176"" style=""display:block;width:100%;max-width:176px;height:auto;border:0;outline:none;text-decoration:none"" /></td>";

        return $@"<table role=""presentation"" class=""unit-card"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""border:1px solid {EmailTemplates.Rule};margin:0 0 20px""><tr>
  {image}
  <td class=""unit-text"" style=""padding:18px;vertical-align:top"">
    <p style=""margin:0 0 6px;font-family:{BodyFont};font-size:11px;letter-spacing:2px;text-transform:uppercase;color:{EmailTemplates.Gold}"">{WebUtility.HtmlEncode(listing.Place)}</p>
    <p style=""margin:0 0 6px;font-family:{HeadFont};font-size:19px;line-height:1.3;color:{EmailTemplates.InkText}"">{WebUtility.HtmlEncode(listing.Title)}</p>
    <p style=""margin:0 0 8px;font-family:{BodyFont};font-size:13px;line-height:1.6;color:{EmailTemplates.Muted}"">{WebUtility.HtmlEncode(listing.Facts)}</p>
    <p style=""margin:0 0 10px;font-family:{HeadFont};font-size:17px;color:{EmailTemplates.InkText}"">{WebUtility.HtmlEncode(listing.Price)}</p>
    <a href=""{WebUtility.HtmlEncode(listing.Url)}"" style=""font-family:{BodyFont};font-size:12px;letter-spacing:1px;text-transform:uppercase;color:{EmailTemplates.Gold};text-decoration:none"">View this unit</a>
  </td>
</tr></table>";
    }


    /// <summary>
    /// A whole development, the way an advert shows one: the cover across the top, then the name, where it is, what it
    /// is, and a link to its page. A unit card answers "this flat"; a project card answers "this building".
    /// </summary>
    private static string ProjectCard(ProjectView project)
    {
        var image = project.ImageUrl is null
            ? string.Empty
            : $@"<tr><td><img src=""{WebUtility.HtmlEncode(project.ImageUrl)}"" alt=""{WebUtility.HtmlEncode(project.Name)}"" width=""536"" style=""display:block;width:100%;max-width:536px;height:auto;border:0;outline:none;text-decoration:none"" /></td></tr>";

        return $@"<table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""border:1px solid {EmailTemplates.Rule};border-collapse:collapse;margin:0 0 20px"">
  {image}
  <tr><td style=""padding:18px;vertical-align:top"">
    <p style=""margin:0 0 6px;font-family:{BodyFont};font-size:11px;letter-spacing:2px;text-transform:uppercase;color:{EmailTemplates.Gold}"">{WebUtility.HtmlEncode(project.Place)}</p>
    <p style=""margin:0 0 6px;font-family:{HeadFont};font-size:21px;line-height:1.3;color:{EmailTemplates.InkText}"">{WebUtility.HtmlEncode(project.Name)}</p>
    <p style=""margin:0 0 10px;font-family:{BodyFont};font-size:13px;line-height:1.6;color:{EmailTemplates.Muted}"">{WebUtility.HtmlEncode(project.Facts)}</p>
    <a href=""{WebUtility.HtmlEncode(project.Url)}"" style=""font-family:{BodyFont};font-size:12px;letter-spacing:1px;text-transform:uppercase;color:{EmailTemplates.Gold};text-decoration:none"">View this project</a>
  </td></tr>
</table>";
    }

    /// <summary>
    /// The projects a campaign points at, read once for the whole document. A project that has been deleted or is no
    /// longer published since the draft was written is left out rather than drawn as an empty card.
    /// </summary>
    private static async Task<Dictionary<Guid, ProjectView>> ResolveProjectsAsync(AppDbContext db, IStorageService storage,
        EmailOptions options, IReadOnlyList<CampaignBlock> blocks, CancellationToken ct)
    {
        var ids = blocks.Where(b => b.Type == CampaignBlocks.Project && b.ProjectId is not null)
            .Select(b => b.ProjectId!.Value).Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<Guid, ProjectView>();

        var projects = await db.Projects.AsNoTracking().Where(p => ids.Contains(p.Id)).ToListAsync(ct);
        var covers = await db.MediaAssets.AsNoTracking()
            .Where(m => m.ProjectId != null && ids.Contains(m.ProjectId.Value) && m.Kind == MediaKind.Image
                        && m.Status == MediaStatus.Ready)
            .OrderByDescending(m => m.IsCover).ThenBy(m => m.SortOrder)
            .ToListAsync(ct);
        var unitCounts = await db.Properties.AsNoTracking()
            .Where(p => p.ProjectId != null && ids.Contains(p.ProjectId.Value))
            .GroupBy(p => p.ProjectId!.Value)
            .Select(g => new { ProjectId = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        var result = new Dictionary<Guid, ProjectView>();
        foreach (var project in projects)
        {
            var cover = covers.FirstOrDefault(m => m.ProjectId == project.Id);
            var facts = new List<string>();
            if (!string.IsNullOrWhiteSpace(project.Developer)) facts.Add(project.Developer!);
            var units = unitCounts.FirstOrDefault(u => u.ProjectId == project.Id)?.Count ?? 0;
            if (units > 0) facts.Add($"{units} unit{(units == 1 ? "" : "s")}");
            if (project.CompletionDate is { } completion) facts.Add($"Delivery {completion:MMMM yyyy}");

            result[project.Id] = new ProjectView(
                project.Name,
                string.IsNullOrWhiteSpace(project.District) ? project.City : $"{project.City} · {project.District}",
                facts.Count == 0 ? project.Status.ToString() : string.Join(" · ", facts),
                $"{options.PublicWebUrl.TrimEnd('/')}/projects/{project.Slug}",
                cover is null ? null : storage.PublicUrl(cover.StorageKey));
        }

        return result;
    }

    /// <summary>
    /// The units a campaign points at, read once for the whole document. A unit that has been deleted or hidden since
    /// the draft was written is left out rather than drawn as an empty card: the reader must never see a price with no
    /// property behind it.
    /// </summary>
    private static async Task<Dictionary<Guid, ListingView>> ResolveListingsAsync(AppDbContext db, IStorageService storage,
        EmailOptions options, IReadOnlyList<CampaignBlock> blocks, CancellationToken ct)
    {
        var ids = blocks.Where(b => b.Type == CampaignBlocks.Listing && b.PropertyId is not null)
            .Select(b => b.PropertyId!.Value).Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<Guid, ListingView>();

        var properties = await db.Properties.AsNoTracking().Where(p => ids.Contains(p.Id)).ToListAsync(ct);
        var covers = await db.MediaAssets.AsNoTracking()
            .Where(m => m.PropertyId != null && ids.Contains(m.PropertyId.Value) && m.Kind == MediaKind.Image
                        && m.Status == MediaStatus.Ready)
            .OrderByDescending(m => m.IsCover).ThenBy(m => m.SortOrder)
            .ToListAsync(ct);

        var result = new Dictionary<Guid, ListingView>();
        foreach (var property in properties)
        {
            var cover = covers.FirstOrDefault(m => m.PropertyId == property.Id);
            var facts = new List<string>();
            if (property.AreaSqm > 0) facts.Add($"{property.AreaSqm:0.#} m²");
            if (property.Bedrooms > 0) facts.Add($"{property.Bedrooms} bedroom{(property.Bedrooms == 1 ? "" : "s")}");
            if (property.Bathrooms > 0) facts.Add($"{property.Bathrooms} bath{(property.Bathrooms == 1 ? "" : "s")}");

            result[property.Id] = new ListingView(
                property.Title,
                string.IsNullOrWhiteSpace(property.District) ? property.City : $"{property.City} · {property.District}",
                $"{property.Price:N0} {property.Currency}",
                facts.Count == 0 ? property.Status.ToString() : string.Join(" · ", facts),
                $"{options.PublicWebUrl.TrimEnd('/')}/properties/{property.Slug}",
                cover is null ? null : storage.PublicUrl(cover.StorageKey));
        }

        return result;
    }
}
