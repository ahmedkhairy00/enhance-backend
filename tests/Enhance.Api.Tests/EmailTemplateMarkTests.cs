using Enhance.Api.Infrastructure.Email;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The mark in the header of every message. The screen and the inbox both show this, so the one thing that must never
/// happen is an image tag pointing at a file that is not there: a workspace that has never uploaded a logo gets the
/// wordmark, which is a finished header, instead of a broken picture in the first thing a reader sees.
/// </summary>
public sealed class EmailTemplateMarkTests
{
    [Fact]
    public void Without_a_logo_the_header_carries_the_wordmark_and_no_image()
    {
        var before = EmailTemplates.LogoUrl;
        try
        {
            EmailTemplates.LogoUrl = string.Empty;

            var html = EmailTemplates.Wrap("Enhance", "A home worth the move", "<p>Body</p>", null, null);

            Assert.DoesNotContain("<img", html, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("ENHANCE", html);
        }
        finally
        {
            EmailTemplates.LogoUrl = before;
        }
    }

    [Fact]
    public void With_a_logo_the_header_points_at_it_and_keeps_the_alt_text()
    {
        var before = EmailTemplates.LogoUrl;
        try
        {
            EmailTemplates.LogoUrl = "https://enhance.example/media/brand/mark.png";

            var html = EmailTemplates.Wrap("Enhance", "A home worth the move", "<p>Body</p>", null, null);

            Assert.Contains("src=\"https://enhance.example/media/brand/mark.png\"", html);
            Assert.Contains("alt=\"Enhance\"", html);
        }
        finally
        {
            EmailTemplates.LogoUrl = before;
        }
    }

    /// <summary>
    /// The failure a reader actually sees: a local address, or a path with no host, reaches the inbox as a broken
    /// image with the alt text in a box. The header falls back to the wordmark instead.
    /// </summary>
    [Theory]
    [InlineData("http://localhost:5080/media/brand/mark.png")]
    [InlineData("http://127.0.0.1/media/brand/mark.png")]
    [InlineData("/media/brand/mark.png")]
    [InlineData("media/brand/mark.png")]
    public void A_mark_a_mail_client_cannot_fetch_falls_back_to_the_wordmark(string url)
    {
        var before = EmailTemplates.LogoUrl;
        try
        {
            EmailTemplates.LogoUrl = url;

            var html = EmailTemplates.Wrap("Enhance", "A home worth the move", "<p>Body</p>", null, null);

            Assert.DoesNotContain("<img", html, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("ENHANCE", html);
        }
        finally
        {
            EmailTemplates.LogoUrl = before;
        }
    }

    [Fact]
    public void The_header_emits_exactly_the_address_that_answers_on_the_host()
    {
        var before = EmailTemplates.LogoUrl;
        try
        {
            // The string the host builds from Storage:PublicBaseUrl, compared as a string rather than reasoned about.
            EmailTemplates.LogoUrl = "https://enahnce.runasp.net/media/brand/mark.png";

            var html = EmailTemplates.Wrap("Enhance", "An enquiry is assigned to you", "<p>Body</p>", null, null);

            Assert.Contains("src=\"https://enahnce.runasp.net/media/brand/mark.png\"", html);
        }
        finally
        {
            EmailTemplates.LogoUrl = before;
        }
    }

    [Fact]
    public void A_base_url_pasted_with_a_trailing_space_still_builds_a_clean_address()
    {
        var before = EmailTemplates.LogoUrl;
        try
        {
            // A value copied out of a host panel often carries a space or a newline. That builds a URL nothing can
            // open, and it looks exactly like a missing file, so the header writes the trimmed address.
            EmailTemplates.LogoUrl = "https://enahnce.runasp.net/media/brand/mark.png\n";

            var html = EmailTemplates.Wrap("Enhance", "An enquiry is assigned to you", "<p>Body</p>", null, null);

            Assert.Contains("src=\"https://enahnce.runasp.net/media/brand/mark.png\"", html);
        }
        finally
        {
            EmailTemplates.LogoUrl = before;
        }
    }
}
