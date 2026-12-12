using System.Net;
using System.Text.Json;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The machine-readable half of a refusal.
///
/// A screen that is not in English cannot translate a sentence it does not own, so every refusal a person can trigger
/// carries a stable code beside the sentence. The sentence stays: it is what the log says and what a client that only
/// speaks English shows. These tests hold the codes that exist today, so renaming one is a deliberate act.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ErrorCodeTests
{
    private readonly ApiFactory _factory;

    public ErrorCodeTests(ApiFactory factory) => _factory = factory;

    private static object NewUser(string email, string role = "Sales") => new
    {
        email,
        fullName = "New Person",
        password = "Test-Member-Pass1",
        role,
        jobTitle = "Broker"
    };

    private static string? CodeOf(JsonElement body, string field)
    {
        if (!body.TryGetProperty("errorCodes", out var codes)) return null;
        if (!codes.TryGetProperty(field, out var entry)) return null;
        return entry.GetProperty("code").GetString();
    }

    [Fact]
    public async Task A_taken_email_answers_with_its_code_beside_the_sentence()
    {
        using var api = new Api(_factory);

        var refused = await api.PostAsync("/api/admin/users", NewUser(ApiFactory.AdminEmail),
            _factory.AlphaAdminToken, ApiFactory.AlphaSlug);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var body = await refused.BodyAsync();

        // The sentence is still there, for the log and for a client that does not translate.
        Assert.Contains("already has an account", body.GetProperty("errors").GetProperty("email")[0].GetString()!);
        Assert.Equal("user.email_taken", CodeOf(body, "email"));
    }

    [Fact]
    public async Task A_second_admin_answers_with_its_code()
    {
        using var api = new Api(_factory);

        var refused = await api.PostAsync("/api/admin/users",
            NewUser($"second-admin-{Guid.NewGuid().ToString("N")[..6]}@alpha.local", role: "Admin"),
            _factory.AlphaAdminToken, ApiFactory.AlphaSlug);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var body = await refused.BodyAsync();
        Assert.Equal("role.admin_exists", CodeOf(body, "role"));
    }

    [Fact]
    public async Task A_password_that_is_too_short_answers_with_its_code_and_its_bounds()
    {
        using var api = new Api(_factory);

        var withShortPassword = new
        {
            email = $"short-{Guid.NewGuid().ToString("N")[..6]}@alpha.local",
            fullName = "New Person",
            password = "abc",
            role = "Sales",
            jobTitle = "Broker"
        };

        var refused = await api.PostAsync("/api/admin/users", withShortPassword, _factory.AlphaAdminToken,
            ApiFactory.AlphaSlug);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var json = await refused.BodyAsync();
        Assert.Equal("user.password_length", CodeOf(json, "password"));
        var parameters = json.GetProperty("errorCodes").GetProperty("password").GetProperty("params");
        Assert.True(parameters.GetProperty("min").GetInt32() > 0);
    }
}
