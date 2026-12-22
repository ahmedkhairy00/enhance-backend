using System.Net;
using System.Text.Json;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// A visitor's browser on a workspace's own site names that workspace twice: it is on the address, and the front
/// sends X-Tenant on every call. A write needs the header. The address is whatever a proxy, a preview host or the
/// deployment's own name resolves to, so letting it choose the workspace for a write is how a stranger's enquiry
/// lands in a workspace nobody named - which is what happened on the live host, where the first label resolved to a
/// real workspace and an unheadered form submission wrote into it.
///
/// Reads keep resolving from the address: reading the site the address answers for is what a visitor does, and
/// getting that wrong shows the wrong page rather than changing the wrong workspace's rows.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class AnonymousWriteNamesItsWorkspaceTests
{
    private readonly ApiFactory _factory;

    public AnonymousWriteNamesItsWorkspaceTests(ApiFactory factory) => _factory = factory;

    private static object Enquiry(string email) => new
    {
        name = "Visitor Without A Header",
        email,
        message = "A form submission that names no workspace."
    };

    private static async Task<int> LeadCountAsync(Api api, string slug, string token)
    {
        var response = await api.GetAsync("/api/admin/leads?pageSize=100", token, slug);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.BodyAsync();
        return body.GetProperty("items").GetArrayLength();
    }

    [Fact]
    public async Task An_anonymous_write_on_a_workspaces_address_with_no_header_is_refused()
    {
        using var api = new Api(_factory);
        var before = await LeadCountAsync(api, ApiFactory.AlphaSlug, _factory.OperatorToken);
        var email = $"address-only-{Guid.NewGuid():N}@example.test";

        var response = await api.PostAsync("/api/leads", Enquiry(email), slug: ApiFactory.AlphaSlug, addressOnly: true);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await response.BodyAsync();
        Assert.Equal("Unknown tenant", body.GetProperty("title").GetString());
        Assert.Contains("must name its workspace", body.GetProperty("detail").GetString());
        // Refused before the endpoint ran: nothing was written to the workspace the address resolves to.
        Assert.Equal(before, await LeadCountAsync(api, ApiFactory.AlphaSlug, _factory.OperatorToken));
    }

    [Fact]
    public async Task An_anonymous_write_with_the_header_lands_in_the_workspace_it_names()
    {
        using var api = new Api(_factory);
        var email = $"headed-{Guid.NewGuid():N}@example.test";
        var alphaBefore = await LeadCountAsync(api, ApiFactory.AlphaSlug, _factory.OperatorToken);

        // No address of its own: the header is the only thing naming a workspace, which is the shape a single
        // address serving several public sites has.
        var response = await api.PostAsync("/api/leads", Enquiry(email), tenantHeader: ApiFactory.BetaSlug);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var beta = await api.GetAsync("/api/admin/leads?pageSize=100", _factory.BetaAdminToken, ApiFactory.BetaSlug);
        var betaEmails = (await beta.BodyAsync()).GetProperty("items").EnumerateArray()
            .Select(row => row.GetProperty("email").GetString()).ToList();
        Assert.Contains(email, betaEmails);

        var alpha = await api.GetAsync("/api/admin/leads?pageSize=100", _factory.OperatorToken, ApiFactory.AlphaSlug);
        var alphaEmails = (await alpha.BodyAsync()).GetProperty("items").EnumerateArray()
            .Select(row => row.GetProperty("email").GetString()).ToList();
        Assert.DoesNotContain(email, alphaEmails);
        Assert.Equal(alphaBefore, alphaEmails.Count);
    }

    [Fact]
    public async Task An_anonymous_read_still_takes_its_workspace_from_the_address()
    {
        using var api = new Api(_factory);

        // No header at all, on the workspace's own address: what a visitor's browser sends when it loads the site.
        var response = await api.GetAsync("/api/properties", slug: ApiFactory.AlphaSlug, addressOnly: true);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.BodyAsync();
        var rows = body.ValueKind == JsonValueKind.Array ? body : body.GetProperty("items");
        Assert.True(rows.GetArrayLength() > 0, "alpha's own address should still list alpha's properties");
    }

    [Fact]
    public async Task A_write_naming_a_workspace_that_does_not_exist_is_refused_by_name()
    {
        using var api = new Api(_factory);
        var response = await api.PostAsync("/api/leads", Enquiry("unknown@example.test"), tenantHeader: "no-such-workspace");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await response.BodyAsync();
        Assert.Equal("Unknown tenant", body.GetProperty("title").GetString());
        Assert.Contains("no-such-workspace", body.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task A_signed_in_write_is_unaffected_by_the_rule()
    {
        using var api = new Api(_factory);
        var list = await api.GetAsync("/api/admin/leads?pageSize=1", _factory.OperatorToken, ApiFactory.AlphaSlug);
        var leadId = (await list.BodyAsync()).GetProperty("items")[0].GetProperty("id").GetString();

        // A token names the workspace, so a signed-in write needs no header and is not refused for lacking one.
        var response = await api.PatchAsync($"/api/admin/leads/{leadId}/vip", new { isVip = true },
            _factory.OperatorToken, ApiFactory.AlphaSlug, addressOnly: true);

        Assert.True(response.IsSuccessStatusCode, $"a signed-in write should still be accepted, got {(int)response.StatusCode}");
    }
}
