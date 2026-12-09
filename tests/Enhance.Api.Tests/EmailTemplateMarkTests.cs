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
            EmailTemplates.LogoUrl = "http://localhost:5080/media/brand/mark.png";

            var html = EmailTemplates.Wrap("Enhance", "A home worth the move", "<p>Body</p>", null, null);

            Assert.Contains("src=\"http://localhost:5080/media/brand/mark.png\"", html);
            Assert.Contains("alt=\"Enhance\"", html);
        }
        finally
        {
            EmailTemplates.LogoUrl = before;
        }
    }
}
