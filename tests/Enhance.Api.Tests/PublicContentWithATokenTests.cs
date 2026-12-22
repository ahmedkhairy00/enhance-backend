using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// A public read must answer the same to everybody. The content routes are anonymous, and a visitor whose browser
/// still holds a token - an expired one, a token from another workspace, anything at all - was getting a 500 with no
/// CORS header instead of the site's own copy, so the front fell back to older wording and only signed-in-looking
/// visitors saw it.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class PublicContentWithATokenTests
{
    private static readonly string[] Routes = ["/api/content/site?lang=en", "/api/content/languages", "/api/content/platform/page"];

    private readonly ApiFactory _factory;

    public PublicContentWithATokenTests(ApiFactory factory) => _factory = factory;

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-token")]
    [InlineData("eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiJub2JvZHkifQ.invalid")]
    public async Task A_public_content_read_answers_a_token_holder_the_same_as_a_stranger(string? token)
    {
        using var api = new Api(_factory);
        foreach (var route in Routes)
        {
            var anonymous = await api.GetAsync(route);
            var withToken = await api.GetAsync(route, token);
            var body = await withToken.TextAsync();

            Assert.True(anonymous.StatusCode == HttpStatusCode.OK, $"{route} anonymous: {anonymous.StatusCode}");
            Assert.True(withToken.StatusCode == HttpStatusCode.OK,
                $"{route} with a token answered {withToken.StatusCode}: {body}");
        }
    }

    [Fact]
    public async Task A_real_token_reads_the_same_public_copy()
    {
        using var api = new Api(_factory);
        var anonymous = await (await api.GetAsync("/api/content/site?lang=en")).BodyAsync();
        var signedIn = await (await api.GetAsync("/api/content/site?lang=en", _factory.OperatorToken)).BodyAsync();

        Assert.Equal(anonymous.GetRawText(), signedIn.GetRawText());
    }
}
