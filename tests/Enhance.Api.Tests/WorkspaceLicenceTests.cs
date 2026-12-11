using System.Net;
using System.Text.Json;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The licence the platform records about a company. Every workspace starts unlicensed and an owner will only appoint
/// a verified company, so this route is what makes the appointment rule reachable at all. A live verification is
/// never cleared or edited without a reason.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class WorkspaceLicenceTests
{
    private readonly ApiFactory _factory;

    public WorkspaceLicenceTests(ApiFactory factory) => _factory = factory;

    private static string Path(Guid id) => $"/api/platform/workspaces/{id}/licence";

    /// <summary>The other workspace, read from the console list so the id is the one the route will use.</summary>
    private static async Task<JsonElement> BetaAsync(Api api, string token)
    {
        var body = await (await api.GetAsync("/api/platform/workspaces?pageSize=100&status=all",
            token, ApiFactory.AlphaSlug)).BodyAsync();
        return body.GetProperty("items").EnumerateArray()
            .First(r => r.GetProperty("slug").GetString() == ApiFactory.BetaSlug);
    }

    [Fact]
    public async Task An_operator_records_a_licence_and_the_console_list_shows_it()
    {
        using var api = new Api(_factory);
        var beta = await BetaAsync(api, _factory.OperatorToken);
        var id = beta.GetProperty("id").GetGuid();

        var recorded = await api.PatchAsync(Path(id), new
        {
            licenceNumber = "BR-4821", licenceAuthority = "Real Estate Public Authority",
            verified = true, note = "Checked the register entry and the number matches the company name."
        }, _factory.OperatorToken);
        Assert.True(recorded.IsSuccessStatusCode, await recorded.TextAsync());
        var body = await recorded.BodyAsync();
        Assert.Equal("BR-4821", body.GetProperty("licenceNumber").GetString());
        Assert.NotEqual(JsonValueKind.Null, body.GetProperty("licenceVerifiedAt").ValueKind);
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("licenceVerifiedByUserId").GetString()));

        var listed = await BetaAsync(api, _factory.OperatorToken);
        Assert.Equal("BR-4821", listed.GetProperty("licenceNumber").GetString());
        Assert.NotEqual(JsonValueKind.Null, listed.GetProperty("licenceVerifiedAt").ValueKind);

        // Put the workspace back the way the rest of the suite finds it.
        var cleared = await api.PatchAsync(Path(id), new
        {
            verified = false, note = "Test cleanup: the fixture workspace is left unverified."
        }, _factory.OperatorToken);
        Assert.True(cleared.IsSuccessStatusCode, await cleared.TextAsync());
    }

    [Fact]
    public async Task A_verified_licence_is_not_cleared_or_replaced_without_a_reason()
    {
        using var api = new Api(_factory);
        var beta = await BetaAsync(api, _factory.OperatorToken);
        var id = beta.GetProperty("id").GetGuid();

        var verified = await api.PatchAsync(Path(id), new
        {
            licenceNumber = "BR-9001", verified = true, note = "Checked against the register."
        }, _factory.OperatorToken);
        Assert.True(verified.IsSuccessStatusCode, await verified.TextAsync());

        var silent = await api.PatchAsync(Path(id), new { verified = false }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.BadRequest, silent.StatusCode);
        Assert.Contains("reason", await silent.TextAsync());

        var swapped = await api.PatchAsync(Path(id), new { licenceNumber = "BR-0000" }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.Conflict, swapped.StatusCode);
        Assert.Contains("Withdraw the verification", await swapped.TextAsync());

        var withdrawn = await api.PatchAsync(Path(id), new
        {
            verified = false, note = "The register shows this number belongs to another company."
        }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, withdrawn.StatusCode);
        var after = await withdrawn.BodyAsync();
        // JSON drops nulls, so a withdrawn verification is an absent key rather than a null one.
        Assert.False(after.TryGetProperty("licenceVerifiedAt", out var verifiedAt) &&
                     verifiedAt.ValueKind != JsonValueKind.Null);
        // The number the company claimed stays on the record; only the verification is withdrawn.
        Assert.Equal("BR-9001", after.GetProperty("licenceNumber").GetString());

        // With the verification gone the descriptive fields are editable again.
        var edited = await api.PatchAsync(Path(id), new { licenceNumber = "BR-0000" }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);

        await api.PatchAsync(Path(id), new { licenceNumber = string.Empty }, _factory.OperatorToken);
    }

    [Fact]
    public async Task Only_the_platform_console_may_record_a_licence()
    {
        using var api = new Api(_factory);
        var beta = await BetaAsync(api, _factory.OperatorToken);
        var id = beta.GetProperty("id").GetGuid();

        // The workspace's own Admin is signed in, and still refused: this is a platform decision.
        var refused = await api.PatchAsync(Path(id), new { licenceNumber = "BR-1", verified = true, note = "self" },
            _factory.BetaAdminToken, ApiFactory.BetaSlug);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Contains("platform.licence", await refused.TextAsync());

        var missing = await api.PatchAsync(Path(Guid.NewGuid()), new { licenceNumber = "BR-1", verified = true, note = "x" },
            _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        // A verification needs something to verify and something said about it.
        var noNumber = await api.PatchAsync(Path(id), new { verified = true, note = "nothing to see" }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.BadRequest, noNumber.StatusCode);
        var noNote = await api.PatchAsync(Path(id), new { licenceNumber = "BR-2", verified = true }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.BadRequest, noNote.StatusCode);
    }
}
