using System.Globalization;
using Enhance.Api.Domain;
using Enhance.Api.Features.Contracts;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Enhance.Api.Infrastructure.Pdf;

/// <summary>
/// Turns a frozen contract document into a PDF, on the server, from the stored text rather than from a picture of a
/// page. The same document always produces the same paper: the body it draws is the body that was written when the
/// contract was printed, and nothing here reads the record or the template.
///
/// The typeface is IBM Plex Sans Arabic, the same family the site uses for Arabic, embedded in the assembly so a host
/// with no fonts installed still shapes Arabic correctly. Shaping is done by the PDF library's own text engine, not
/// by the operating system, so the Arabic page looks the same on every server.
/// </summary>
public sealed class ContractPdfWriter
{
    private const string FontFamily = "IBM Plex Sans Arabic";

    private static readonly Lazy<bool> FontsReady = new(RegisterFonts, isThreadSafe: true);

    private static bool RegisterFonts()
    {
        // QuestPDF is free for a company under a million dollars of revenue and needs a licence above that. The
        // setting lives here, in one place, so that decision is a one-line change when it stops being true.
        QuestPDF.Settings.License = LicenseType.Community;

        var assembly = typeof(ContractPdfWriter).Assembly;
        var registered = false;
        foreach (var name in new[]
                 {
                     "Enhance.Api.Assets.fonts.IBMPlexSansArabic-Regular.ttf",
                     "Enhance.Api.Assets.fonts.IBMPlexSansArabic-SemiBold.ttf",
                     "Enhance.Api.Assets.fonts.IBMPlexSansArabic-Bold.ttf"
                 })
        {
            try
            {
                QuestPDF.Drawing.FontManager.RegisterFontFromEmbeddedResource(assembly, name);
                registered = true;
            }
            catch (Exception)
            {
                // A build that lost its embedded fonts still produces a PDF in a system typeface rather than a 500.
            }
        }
        return registered;
    }

    public byte[] Build(ContractDocument document, string workspaceName)
    {
        _ = FontsReady.Value;

        var rtl = string.Equals(document.Direction, "rtl", StringComparison.OrdinalIgnoreCase);
        var lines = string.IsNullOrWhiteSpace(document.Body)
            ? Array.Empty<string>()
            : document.Body.Replace("\r\n", "\n").Split('\n');

        return Document.Create(container =>
            {
                container.Page(page =>
                {
                    page.Size(PageSizes.A4);
                    page.Margin(2, Unit.Centimetre);
                    page.DefaultTextStyle(style =>
                    {
                        var baseStyle = style.FontFamily(FontFamily).FontSize(11).LineHeight(1.55f).FontColor(Colors.Grey.Darken4);
                        return rtl ? baseStyle.DirectionFromRightToLeft() : baseStyle.DirectionFromLeftToRight();
                    });

                    page.Header().Column(header =>
                    {
                        header.Item().Row(row =>
                        {
                            // A fixed gutter between the two lines of the head: without it the workspace name and the
                            // contract title meet in the middle and read as one word. The row keeps its cells in the
                            // order they are added, whatever the direction, so an Arabic page adds them the other way
                            // round: the name on the right margin and the title on the left, the same two ends the
                            // print view gives a reader who starts at the right.
                            var cells = new List<Action>
                            {
                                () => row.RelativeItem().Element(cell =>
                                    Cell(cell, workspaceName, rtl, 12, Colors.Grey.Darken4, semiBold: true)),
                                () => row.ConstantItem(24),
                                () => row.RelativeItem().Element(cell =>
                                    Cell(cell, document.Title, rtl, 9, Colors.Grey.Darken1, alignEnd: true))
                            };
                            if (rtl) cells.Reverse();
                            foreach (var draw in cells) draw();
                        });
                        header.Item().PaddingTop(6).LineHorizontal(0.75f).LineColor(Colors.Grey.Medium);
                    });

                    page.Content().PaddingVertical(14).Column(column =>
                    {
                        foreach (var line in lines)
                        {
                            if (string.IsNullOrWhiteSpace(line))
                            {
                                column.Item().Height(7);
                                continue;
                            }

                            // The paragraph's own direction, decided line by line the way the print view decides it: a
                            // line that begins with a clause number begins with a digit, and a digit carries no
                            // direction of its own, so a paragraph drawn in one fixed direction prints the sentence
                            // first and leaves the number at the far end of the clause. The direction has to sit on the
                            // item the text is drawn in - the same thing the footer stamp needed - because a style or a
                            // span carries no base direction the layout engine acts on. Deciding per line also keeps an
                            // English clause inside an Arabic paper reading left to right.
                            var lineRtl = string.Equals(ContractPlaceholders.Direction(line, document.Direction), "rtl",
                                StringComparison.OrdinalIgnoreCase);
                            var item = column.Item().PaddingBottom(5);
                            item = lineRtl ? item.ContentFromRightToLeft() : item.ContentFromLeftToRight();
                            item.Text(text =>
                            {
                                text.DefaultTextStyle(style => style.FontFamily(FontFamily).FontSize(11).LineHeight(1.55f)
                                    .FontColor(Colors.Grey.Darken4));
                                if (lineRtl) text.AlignRight();
                                text.Span(line);
                            });
                        }
                    });

                    page.Footer().Column(footer =>
                    {
                        footer.Item().LineHorizontal(0.5f).LineColor(Colors.Grey.Lighten1);
                        footer.Item().PaddingTop(4).Row(row =>
                        {
                            // The stamp is the moment the document was frozen, not the moment it was printed: a copy
                            // printed a year later carries the same date as the one that was signed. It is written the
                            // same way on both pages, in the one form a reader cannot mistake: a month name and digits
                            // in the order the print view shows them.
                            // The same culture the page's own dates are written in: an Arabic document does not carry an
                            // English month and a Latin clock in its footer.
                            var stamp = ContractPlaceholders.FrozenDate(document.CreatedAt, rtl);
                            var label = rtl ? $"نسخة محفوظة · إصدار {document.ContractVersion}" : $"Frozen copy · version {document.ContractVersion}";

                            var cells = new List<Action>
                            {
                                () => row.RelativeItem().Element(cell => Cell(cell, label, rtl, 8, Colors.Grey.Darken1)),
                                () => row.RelativeItem().Element(cell =>
                                {
                                    cell.AlignCenter().Text(text =>
                                    {
                                        text.DefaultTextStyle(style => style.FontFamily(FontFamily).FontSize(8)
                                            .FontColor(Colors.Grey.Darken1));
                                        if (rtl) text.AlignRight();
                                        text.CurrentPageNumber();
                                        text.Span(" / ");
                                        text.TotalPages();
                                    });
                                }),
                                () => row.RelativeItem().Element(cell => Stamp(cell, stamp, rtl))
                            };
                            if (rtl) cells.Reverse();
                            foreach (var draw in cells) draw();
                        });
                    });
                });
            })
            .WithMetadata(new DocumentMetadata
            {
                Title = document.Title,
                Author = workspaceName,
                Subject = document.LanguageCode,
                Creator = "Enhance"
            })
            .GeneratePdf();
    }

    private static void Stamp(IContainer cell, string value, bool rtl)
    {
        // The direction belongs to the container, not to the span: a date is digits around a month name, and a span's
        // own direction does not reorder them - the container's does. On an Arabic page the day has to be the first
        // thing a reader meets when the line is read from the right, which is how anyone checks a date.
        var container = rtl ? cell.ContentFromRightToLeft().AlignLeft() : cell.AlignRight();
        container.Text(text =>
        {
            text.DefaultTextStyle(style => style.FontFamily(FontFamily).FontSize(8).FontColor(Colors.Grey.Darken1));
            text.Span(value);
        });
    }

    private static void Cell(IContainer cell, string value, bool rtl, float size, string colour,
        bool semiBold = false, bool alignEnd = false)
    {
        var container = alignEnd ? (rtl ? cell.AlignLeft() : cell.AlignRight()) : (rtl ? cell.AlignRight() : cell.AlignLeft());
        container.Text(text =>
        {
            text.DefaultTextStyle(style =>
            {
                var built = style.FontFamily(FontFamily).FontSize(size).FontColor(colour);
                if (semiBold) built = built.SemiBold();
                return built;
            });
            if (rtl) text.AlignRight();
            text.Span(value);
        });
    }
}
