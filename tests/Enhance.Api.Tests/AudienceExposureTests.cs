using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// GET /api/admin/audiences reports how many people each audience holds: the workspace's staff accounts, the people
/// who enquired, every role with its own count, and the sellers on contracts. Those are counts of people, so two
/// questions decide whether the screen is safe: who may ask it, and which workspace the answer is about.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class AudienceExposureTests
{
    private readonly ApiFactory _factory;

    public AudienceExposureTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Only_an_admin_of_the_workspace_may_ask_how_many_people_it_holds()
    {
        using var api = new Api(_factory);

        // The route sits behind the Admin policy, the same one the campaigns it feeds sit behind: a salesperson, an
        // editor and a customer cannot enumerate the customer and lead base through it.
        foreach (var token in new[] { _factory.SalesToken, _factory.EditorToken, _factory.CustomerToken, _factory.ManagerToken })
        {
            var refused = await api.GetAsync("/api/admin/audiences", token, ApiFactory.AlphaSlug);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }

        var anonymous = await api.GetAsync("/api/admin/audiences", null, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        var allowed = await api.GetAsync("/api/admin/audiences", _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }

    [Fact]
    public async Task The_counts_are_the_caller_own_workspace_whatever_the_address_says()
    {
        using var api = new Api(_factory);

        var own = await api.GetAsync("/api/admin/audiences", _factory.BetaAdminToken, ApiFactory.BetaSlug);
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        var beta = await own.BodyAsync();
        var betaUsers = beta.GetProperty("users").GetInt32();

        // The signed-in workspace comes from the token, so the address cannot point this at another workspace: asked
        // from beta's account while naming alpha, the answer is still beta's.
        var addressed = await api.GetAsync("/api/admin/audiences", _factory.BetaAdminToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, addressed.StatusCode);
        Assert.Equal(betaUsers, (await addressed.BodyAsync()).GetProperty("users").GetInt32());

        // And the header, which is the other thing a caller can name a workspace with, is refused outright rather
        // than quietly ignored: it may confirm the token's workspace and nothing else.
        var header = await api.GetAsync("/api/admin/audiences", _factory.BetaAdminToken, ApiFactory.BetaSlug,
            tenantHeader: ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.Forbidden, header.StatusCode);
        Assert.Contains("not the workspace this token was signed for",
            (await header.BodyAsync()).GetProperty("detail").GetString());

        // Alpha really is a different size, so the assertion above is not comparing two zeroes.
        var alpha = await api.GetAsync("/api/admin/audiences", _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, alpha.StatusCode);
        Assert.NotEqual(betaUsers, (await alpha.BodyAsync()).GetProperty("users").GetInt32());
    }

    [Fact]
    public async Task A_role_with_nobody_in_it_is_reported_as_zero_rather_than_left_out()
    {
        using var api = new Api(_factory);
        var response = await api.GetAsync("/api/admin/audiences", _factory.BetaAdminToken, ApiFactory.BetaSlug);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // Beta's workspace is one person: the other roles are still listed, at zero, so an empty audience reads as
        // empty before the send instead of a group that quietly sends to nobody.
        var roles = (await response.BodyAsync()).GetProperty("roles").EnumerateArray().ToList();
        Assert.Contains(roles, row => row.GetProperty("role").GetString() == "Admin" && row.GetProperty("count").GetInt32() == 1);
        Assert.Contains(roles, row => row.GetProperty("role").GetString() == "Manager" && row.GetProperty("count").GetInt32() == 0);
        Assert.Contains(roles, row => row.GetProperty("role").GetString() == "Customer" && row.GetProperty("count").GetInt32() == 0);
    }
}
