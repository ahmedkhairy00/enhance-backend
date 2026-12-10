using System.Text.Json;
using System.Text.Json.Serialization;

namespace Enhance.Api.Features.Email;

/// <summary>
/// One piece of a composed campaign. A block carries only the fields its type reads, and the renderer ignores the
/// rest, so a draft stored by an older editor keeps working when a type gains a field.
/// </summary>
public sealed record CampaignBlock
{
    public string Type { get; init; } = string.Empty;

    /// <summary>The heading of a heading block, the label of a button, the headline of a hero.</summary>
    public string? Title { get; init; }

    /// <summary>The body of a text or quote block, the line under a hero headline, the caption under an image.</summary>
    public string? Text { get; init; }

    /// <summary>Where a button points. Web, mail and telephone links only.</summary>
    public string? Url { get; init; }

    public string? ImageUrl { get; init; }

    /// <summary>What the image says to a reader who cannot see it. Not decoration: a campaign without it is unreadable
    /// to a screen reader and to the many inboxes that block images by default.</summary>
    public string? Alt { get; init; }

    /// <summary>The unit a listing block shows, resolved from the catalogue when the email is rendered.</summary>
    public Guid? PropertyId { get; init; }

    /// <summary>The project a project block shows, resolved from the catalogue when the email is rendered.</summary>
    public Guid? ProjectId { get; init; }
}

/// <summary>
/// The block document a campaign body is made of, and the only place that decides what a block may contain.
///
/// The set is deliberately small. Every block here is one a brokerage actually sends: a panel with a photograph and
/// a headline, a paragraph, a picture, a button, a unit card pulled from its own catalogue, a quote, a rule and air.
/// A rich-text box can hold any of them and also a broken table, a web font, a float and a script; a typed block
/// cannot, which is why the composer composes blocks and the server renders them.
/// </summary>
public static class CampaignBlocks
{
    public const string Hero = "hero";
    public const string Heading = "heading";
    public const string Text = "text";
    public const string Image = "image";
    public const string Video = "video";
    public const string Button = "button";
    public const string Listing = "listing";
    public const string Project = "project";
    public const string Quote = "quote";
    public const string Divider = "divider";
    public const string Spacer = "spacer";

    public static readonly IReadOnlyList<string> Types =
        [Hero, Heading, Text, Image, Video, Button, Listing, Project, Quote, Divider, Spacer];

    public const int MaxBlocks = 40;
    public const int MaxJsonLength = 60_000;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>
    /// A block document and the reason it was refused. A refusal names the block by its position so the composer can
    /// put the message on the row the person is looking at instead of on the form as a whole.
    /// </summary>
    public sealed record Result(IReadOnlyList<CampaignBlock> Blocks, string? Error)
    {
        public bool Ok => Error is null;
    }

    /// <summary>Reads a stored document. A document this code cannot read is empty, never a crash: a campaign written
    /// by an older version must still open in the list and the editor.</summary>
    public static Result Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new(Array.Empty<CampaignBlock>(), null);
        if (json.Length > MaxJsonLength) return new(Array.Empty<CampaignBlock>(), "The campaign body is too large to store.");
        try
        {
            var blocks = JsonSerializer.Deserialize<List<CampaignBlock>>(json, Json);
            return Normalize(blocks);
        }
        catch (JsonException)
        {
            return new(Array.Empty<CampaignBlock>(), "The campaign body could not be read.");
        }
    }

    public static string Serialize(IEnumerable<CampaignBlock> blocks) => JsonSerializer.Serialize(blocks, Json);

    /// <summary>Trims, drops the fields a type does not use, and refuses anything the renderer could not draw.</summary>
    public static Result Normalize(IEnumerable<CampaignBlock>? blocks)
    {
        if (blocks is null) return new(Array.Empty<CampaignBlock>(), null);
        var list = blocks.Where(b => b is not null).ToList();
        if (list.Count > MaxBlocks) return new(Array.Empty<CampaignBlock>(), $"A campaign can hold at most {MaxBlocks} blocks.");

        var clean = new List<CampaignBlock>(list.Count);
        for (var index = 0; index < list.Count; index++)
        {
            var block = list[index];
            var position = index + 1;
            var type = (block.Type ?? string.Empty).Trim().ToLowerInvariant();
            if (!Types.Contains(type)) return new(Array.Empty<CampaignBlock>(), $"Block {position} is of a type this editor does not have.");

            var title = Clean(block.Title);
            var text = Clean(block.Text);
            var url = Clean(block.Url);
            var image = Clean(block.ImageUrl);
            var alt = Clean(block.Alt);

            string? error = type switch
            {
                Hero => Required(title, position, "headline") ?? TooLong(title, 140, position, "headline")
                        ?? Optional(text, 400, position) ?? Optional(alt, 160, position)
                        ?? (image is null ? null : WebUrl(image, position, "image")),
                Heading => Required(title, position, "heading") ?? TooLong(title, 140, position, "heading"),
                Text => Required(text, position, "text") ?? TooLong(text, 4000, position, "text"),
                Quote => Required(text, position, "quote") ?? TooLong(text, 600, position, "quote"),
                Image => Required(image, position, "image") ?? WebUrl(image!, position, "image")
                         ?? Optional(alt, 160, position) ?? Optional(text, 200, position),
                // A video cannot play inside an inbox, so the block is a cover picture and a button that opens the
                // film in the browser. Pretending otherwise would ship a block that does nothing in Outlook.
                Video => Required(image, position, "cover picture") ?? WebUrl(image!, position, "cover picture")
                         ?? Required(url, position, "video link") ?? WebUrl(url!, position, "video link")
                         ?? Optional(title, 60, position) ?? Optional(alt, 160, position),
                Button => Required(title, position, "label") ?? TooLong(title, 60, position, "label")
                          ?? Required(url, position, "link") ?? LinkUrl(url!, position),
                Listing => block.PropertyId is null || block.PropertyId == Guid.Empty
                    ? $"Block {position} needs a unit from the catalogue."
                    : null,
                Project => block.ProjectId is null || block.ProjectId == Guid.Empty
                    ? $"Block {position} needs a project from the catalogue."
                    : null,
                Divider or Spacer => null,
                _ => null
            };
            if (error is not null) return new(Array.Empty<CampaignBlock>(), error);

            clean.Add(type switch
            {
                Hero => new CampaignBlock { Type = type, Title = title, Text = text, ImageUrl = image, Alt = alt },
                Heading => new CampaignBlock { Type = type, Title = title },
                Text => new CampaignBlock { Type = type, Text = text },
                Quote => new CampaignBlock { Type = type, Text = text },
                Image => new CampaignBlock { Type = type, ImageUrl = image, Alt = alt, Text = text },
                Video => new CampaignBlock { Type = type, ImageUrl = image, Url = url, Title = title, Alt = alt },
                Button => new CampaignBlock { Type = type, Title = title, Url = url },
                Listing => new CampaignBlock { Type = type, PropertyId = block.PropertyId },
                Project => new CampaignBlock { Type = type, ProjectId = block.ProjectId },
                _ => new CampaignBlock { Type = type }
            });
        }

        return new(clean, null);
    }

    /// <summary>
    /// What a new campaign opens on. It is the shape of the template he made himself in 2021: a dark panel, a gold
    /// rule, a photograph, one headline, one line of copy and a single button. Drawn with the same blocks the editor
    /// offers, so every piece of it can be replaced rather than a picture of a design nobody can edit.
    /// </summary>
    public static IReadOnlyList<CampaignBlock> Starter(string? heroImageUrl, string? listingUrl, Guid? propertyId)
    {
        var blocks = new List<CampaignBlock>
        {
            new()
            {
                Type = Hero,
                Title = "A home worth the move",
                Text = "Hand-picked units in Cairo's newest districts, with the paperwork handled for you.",
                ImageUrl = heroImageUrl,
                Alt = "A residence from our current collection"
            },
            new()
            {
                Type = Text,
                Text = "Every unit in this list is checked before it reaches you: the approval on file, the price the owner "
                     + "will actually sign at, and the delivery date in writing. Reply to this email and an advisor will "
                     + "answer with the papers."
            }
        };

        if (propertyId is { } id && id != Guid.Empty) blocks.Add(new CampaignBlock { Type = Listing, PropertyId = id });

        blocks.Add(new CampaignBlock
        {
            Type = Button,
            Title = "See the collection",
            Url = listingUrl ?? "https://example.com/properties"
        });

        return blocks;
    }

    private static string? Clean(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrWhiteSpace(trimmed) ? null : trimmed;
    }

    private static string? Required(string? value, int position, string what) =>
        value is null ? $"Block {position} needs a {what}." : null;

    private static string? TooLong(string? value, int max, int position, string what) =>
        value is not null && value.Length > max ? $"Block {position}: the {what} must be at most {max} characters." : null;

    private static string? Optional(string? value, int max, int position) => TooLong(value, max, position, "text");

    private static string? WebUrl(string? value, int position, string what) =>
        IsWebUrl(value) ? null : $"Block {position}: the {what} link must start with http:// or https://.";

    private static string? LinkUrl(string? value, int position) =>
        IsWebUrl(value) || IsMessageUrl(value)
            ? null
            : $"Block {position}: the link must be a web address, a mailto: address or a tel: number.";

    public static bool IsWebUrl(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private static bool IsMessageUrl(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeMailto || uri.Scheme == "tel");
}
