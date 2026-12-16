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

    [Fact]
    public async Task A_switched_off_account_is_refused_with_the_code_that_says_so()
    {
        using var api = new Api(_factory);

        // A workspace of its own. The shared fixture sits at its seat ceiling, so a new member there fails for a reason
        // that has nothing to do with the rule this test is about - and a test that needs a spare seat is a test that
        // breaks again the next time somebody adds a case.
        var ownerEmail = $"switch-off-{Guid.NewGuid():N}@switchoff.local";
        var signup = await api.PostAsync("/api/auth/signup", new
        {
            companyName = "Switch Off Realty", fullName = "Switch Off Owner", email = ownerEmail,
            password = ApiFactory.MemberPassword
        });
        Assert.True(signup.IsSuccessStatusCode, await signup.TextAsync());

        var owner = (await (await api.PostAsync("/api/auth/login",
                new { email = ownerEmail, password = ApiFactory.MemberPassword })).BodyAsync())
            .GetProperty("token").GetString()!;
        var slug = (await (await api.GetAsync("/api/auth/me", owner)).BodyAsync())
            .GetProperty("tenant").GetProperty("slug").GetString()!;

        var email = $"switched-off-{Guid.NewGuid().ToString("N")[..6]}@switchoff.local";
        var created = await api.PostAsync("/api/admin/users", NewUser(email), owner, slug);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var id = (await created.BodyAsync()).GetProperty("id").GetString();

        // Signing in once proves the account and the password are good, so the refusal below is about being switched off.
        var before = await api.PostAsync("/api/auth/login", new { email, password = "Test-Member-Pass1" });
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);

        var off = await api.PatchAsync($"/api/admin/users/{id}/active", new { isActive = false }, owner, slug);
        Assert.Equal(HttpStatusCode.NoContent, off.StatusCode);

        var refused = await api.PostAsync("/api/auth/login", new { email, password = "Test-Member-Pass1" });
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        var body = await refused.BodyAsync();

        // The code, because a console in Arabic has to say this in Arabic. The sentence stays for the log.
        Assert.Equal("auth.account_disabled", body.GetProperty("errorCode").GetString());
        Assert.Contains("disabled", body.GetProperty("detail").GetString()!);
    }
}
