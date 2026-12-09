using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The harness proving itself: the application starts, seeds, signs people in, and the workspace boundary holds.
/// If any of these fail, every other test in the suite is meaningless.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class SmokeTests
{
    private readonly ApiFactory _factory;

    public SmokeTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Health_answers()
    {
        using var api = new Api(_factory);
        var response = await api.GetAsync("/api/health", slug: ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.BodyAsync();
        Assert.Equal("ok", body.GetProperty("status").GetString());
    }

    [Fact]
    public async Task The_seeded_operator_signs_in_with_email_alone()
    {
        using var api = new Api(_factory);
        var response = await api.PostAsync("/api/auth/login",
            new { email = ApiFactory.AdminEmail, password = ApiFactory.AdminPassword });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.BodyAsync();
        Assert.Equal(ApiFactory.AlphaSlug, body.GetProperty("user").GetProperty("tenant").GetProperty("slug").GetString());
        Assert.Contains("PlatformOwner", body.GetProperty("user").GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
    }

    [Fact]
    public async Task A_beta_token_reads_beta_and_not_alpha_on_the_shared_address()
    {
        using var api = new Api(_factory);
        var beta = await (await api.GetAsync("/api/admin/users", _factory.BetaAdminToken, ApiFactory.AlphaSlug)).BodyAsync();
        var emails = beta.GetProperty("items").EnumerateArray().Select(u => u.GetProperty("email").GetString()).ToList();
        Assert.Contains(ApiFactory.BetaEmail, emails);
        Assert.DoesNotContain(ApiFactory.AdminEmail, emails);
    }

    [Fact]
    public async Task X_tenant_may_only_confirm_the_token()
    {
        using var api = new Api(_factory);
        var same = await api.GetAsync("/api/admin/users", _factory.BetaAdminToken, tenantHeader: ApiFactory.BetaSlug);
        Assert.Equal(HttpStatusCode.OK, same.StatusCode);

        var other = await api.GetAsync("/api/admin/users", _factory.BetaAdminToken, tenantHeader: ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.Forbidden, other.StatusCode);
    }

    [Fact]
    public async Task The_public_site_follows_the_address_for_anonymous_callers()
    {
        using var api = new Api(_factory);
        var alpha = await (await api.GetAsync("/api/content/site", slug: ApiFactory.AlphaSlug)).BodyAsync();
        var beta = await (await api.GetAsync("/api/content/site", slug: ApiFactory.BetaSlug)).BodyAsync();
        Assert.NotEqual(alpha.GetProperty("settings").GetProperty("brand.name").GetString(),
            beta.GetProperty("settings").GetProperty("brand.name").GetString());
    }
}
