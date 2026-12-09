using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>Sign-up, sign-in and the session: the flows a trial customer meets first.</summary>
[Collection(ApiCollection.Name)]
public sealed class AuthTests
{
    private readonly ApiFactory _factory;

    public AuthTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Sign_in_with_email_alone_lands_in_the_right_workspace()
    {
        using var api = new Api(_factory);
        var response = await api.PostAsync("/api/auth/login", new { email = ApiFactory.BetaEmail, password = ApiFactory.MemberPassword });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.BodyAsync();
        Assert.Equal(ApiFactory.BetaSlug, body.GetProperty("user").GetProperty("tenant").GetProperty("slug").GetString());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("token").GetString()));
    }

    [Fact]
    public async Task The_address_does_not_decide_who_signs_in()
    {
        using var api = new Api(_factory);
        var response = await api.PostAsync("/api/auth/login",
            new { email = ApiFactory.BetaEmail, password = ApiFactory.MemberPassword }, slug: ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(ApiFactory.BetaSlug,
            (await response.BodyAsync()).GetProperty("user").GetProperty("tenant").GetProperty("slug").GetString());
    }

    [Theory]
    [InlineData("beta@beta.local", "wrong-password")]
    [InlineData("nobody@nowhere.local", "Test-Member-Pass1")]
    public async Task Bad_credentials_answer_the_same_way(string email, string password)
    {
        using var api = new Api(_factory);
        var response = await api.PostAsync("/api/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.DoesNotContain("workspace", (await response.TextAsync()).ToLowerInvariant());
    }

    [Fact]
    public async Task Empty_credentials_are_a_field_error()
    {
        using var api = new Api(_factory);
        var response = await api.PostAsync("/api/auth/login", new { email = "", password = "" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.BodyAsync();
        Assert.True(body.GetProperty("errors").TryGetProperty("email", out _));
        Assert.True(body.GetProperty("errors").TryGetProperty("password", out _));
    }

    [Fact]
    public async Task Me_returns_the_signed_in_person_and_their_workspace()
    {
        using var api = new Api(_factory);
        var response = await api.GetAsync("/api/auth/me", _factory.BetaAdminToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.BodyAsync();
        Assert.Equal(ApiFactory.BetaEmail, body.GetProperty("email").GetString());
        Assert.Equal(ApiFactory.BetaSlug, body.GetProperty("tenant").GetProperty("slug").GetString());
        Assert.Contains("Admin", body.GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
    }

    [Fact]
    public async Task Changing_a_password_needs_the_current_one()
    {
        using var api = new Api(_factory);
        var refused = await api.PostAsync("/api/auth/change-password",
            new { currentPassword = "Not-The-Password1", newPassword = "Another-Pass1" }, _factory.CustomerToken);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        var tooShort = await api.PostAsync("/api/auth/change-password",
            new { currentPassword = ApiFactory.MemberPassword, newPassword = "short" }, _factory.CustomerToken);
        Assert.Equal(HttpStatusCode.BadRequest, tooShort.StatusCode);
    }

    [Fact]
    public async Task Signup_validates_every_field()
    {
        using var api = new Api(_factory);
        var response = await api.PostAsync("/api/auth/signup",
            new { companyName = "X", fullName = "Y", email = "not-an-email", password = "short" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await response.BodyAsync()).GetProperty("errors");
        Assert.True(errors.TryGetProperty("companyName", out _));
        Assert.True(errors.TryGetProperty("fullName", out _));
        Assert.True(errors.TryGetProperty("email", out _));
        Assert.True(errors.TryGetProperty("password", out _));
    }

    [Fact]
    public async Task A_duplicate_email_is_a_field_error_not_a_crash()
    {
        using var api = new Api(_factory);
        var response = await api.PostAsync("/api/auth/signup",
            new { companyName = "Beta Again", fullName = "Beta Again", email = ApiFactory.BetaEmail.ToUpperInvariant(), password = "Pass-1234" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await response.BodyAsync()).GetProperty("errors");
        Assert.True(errors.TryGetProperty("email", out var email));
        Assert.Contains("already", email[0].GetString());
    }

    [Fact]
    public async Task Signup_creates_a_workspace_on_the_published_trial()
    {
        using var api = new Api(_factory);
        var trial = await (await api.GetAsync("/api/public/trial")).BodyAsync();
        var response = await api.PostAsync("/api/auth/signup", new
        {
            companyName = "Trial Workspace", fullName = "Trial Owner", email = "trial@trial.local", password = "Pass-1234"
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.BodyAsync();
        Assert.Equal(trial.GetProperty("planCode").GetString(), body.GetProperty("planCode").GetString());
        Assert.Equal(trial.GetProperty("trialDays").GetInt32(), body.GetProperty("trialDays").GetInt32());
        Assert.Equal("trialing", body.GetProperty("status").GetString());
        Assert.False(body.TryGetProperty("token", out _));

        var days = (body.GetProperty("trialEndsAt").GetDateTimeOffset() - DateTimeOffset.UtcNow).TotalDays;
        Assert.InRange(days, trial.GetProperty("trialDays").GetInt32() - 1, trial.GetProperty("trialDays").GetInt32() + 0.1);

        // and the new owner can sign in immediately, with the email alone
        var login = await api.PostAsync("/api/auth/login", new { email = "trial@trial.local", password = "Pass-1234" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    [Fact]
    public async Task The_public_trial_offer_matches_what_a_workspace_gets()
    {
        using var api = new Api(_factory);
        var trial = await (await api.GetAsync("/api/public/trial")).BodyAsync();
        Assert.Equal("growth", trial.GetProperty("planCode").GetString());
        Assert.Equal("Growth", trial.GetProperty("planName").GetString());
        Assert.Equal(14, trial.GetProperty("trialDays").GetInt32());

        var page = await (await api.GetAsync("/api/platform/workspaces?search=beta", _factory.OperatorToken)).BodyAsync();
        var row = page.GetProperty("items")[0];
        Assert.Equal("growth", row.GetProperty("planCode").GetString());
        Assert.True(row.GetProperty("isTrial").GetBoolean());
        Assert.True(row.TryGetProperty("trialEndsAt", out _));
    }
}
