using System.Net;
using Enhance.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The number on an account, through the route the account screen calls:
///
/// it is stored in one international shape whatever the person typed; a number typed in local form is only stored
/// when the person said which country it is in; a number of the wrong length for its country is refused with a
/// message naming the country, and nothing is written; a number that contradicts the country picked is refused; and
/// the number the reset code goes to is the number that was saved, not the text that was typed.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class AccountPhoneTests
{
    private readonly ApiFactory _factory;

    public AccountPhoneTests(ApiFactory factory) => _factory = factory;

    [Theory]
    [InlineData("0100 000 0000", "EG", "+201000000000")]
    [InlineData("+20 (100) 000-0000", null, "+201000000000")]
    [InlineData("00201000000000", null, "+201000000000")]
    [InlineData("0501234567", "SA", "+966501234567")]
    public async Task The_number_is_stored_international_whatever_was_typed(string typed, string? country, string expected)
    {
        using var api = new Api(_factory);
        var (email, token) = await MemberAsync(api);

        var saved = await api.PatchAsync("/api/auth/phone", new { phone = typed, country }, token);
        Assert.True(saved.IsSuccessStatusCode, await saved.TextAsync());
        Assert.Equal(expected, (await saved.BodyAsync()).GetProperty("phoneNumber").GetString());

        // The row, not just the answer: the session and the reset screen both read this value back.
        var stored = await WithDbAsync(db => db.Users.IgnoreQueryFilters().Where(u => u.Email == email)
            .Select(u => u.PhoneNumber).FirstAsync());
        Assert.Equal(expected, stored);
        Assert.Equal(expected, (await (await api.GetAsync("/api/auth/me", token)).BodyAsync())
            .GetProperty("phoneNumber").GetString());
    }

    [Fact]
    public async Task A_local_number_with_no_country_is_refused_and_nothing_is_stored()
    {
        using var api = new Api(_factory);
        var (email, token) = await MemberAsync(api);

        var refused = await api.PatchAsync("/api/auth/phone", new { phone = "01000000000" }, token);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var message = (await refused.BodyAsync()).GetProperty("errors").GetProperty("phone")[0].GetString()!;
        Assert.Contains("country code", message);

        Assert.Null(await WithDbAsync(db => db.Users.IgnoreQueryFilters().Where(u => u.Email == email)
            .Select(u => u.PhoneNumber).FirstAsync()));
    }

    [Fact]
    public async Task A_number_the_wrong_length_for_its_country_is_refused_in_words_that_name_it()
    {
        using var api = new Api(_factory);
        var (email, token) = await MemberAsync(api);

        // A Saudi mobile written with one digit too few, and the country the person picked is Saudi Arabia.
        var refused = await api.PatchAsync("/api/auth/phone", new { phone = "050123456", country = "SA" }, token);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var message = (await refused.BodyAsync()).GetProperty("errors").GetProperty("phone")[0].GetString()!;
        Assert.Contains("Saudi Arabia", message);
        Assert.Contains("+966", message);
        Assert.Contains("9", message);

        Assert.Null(await WithDbAsync(db => db.Users.IgnoreQueryFilters().Where(u => u.Email == email)
            .Select(u => u.PhoneNumber).FirstAsync()));
    }

    [Fact]
    public async Task A_number_that_contradicts_the_country_picked_is_refused()
    {
        using var api = new Api(_factory);
        var (email, token) = await MemberAsync(api);

        var refused = await api.PatchAsync("/api/auth/phone", new { phone = "+971501234567", country = "EG" }, token);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("Egypt",
            (await refused.BodyAsync()).GetProperty("errors").GetProperty("phone")[0].GetString());

        // The same number with the country it really belongs to is stored.
        var saved = await api.PatchAsync("/api/auth/phone", new { phone = "+971501234567", country = "AE" }, token);
        Assert.True(saved.IsSuccessStatusCode, await saved.TextAsync());
    }

    [Fact]
    public async Task A_country_the_application_does_not_know_is_a_field_error_on_the_country()
    {
        using var api = new Api(_factory);
        var (email, token) = await MemberAsync(api);

        var refused = await api.PatchAsync("/api/auth/phone", new { phone = "+201000000000", country = "ZZ" }, token);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var errors = (await refused.BodyAsync()).GetProperty("errors");
        Assert.True(errors.TryGetProperty("country", out _));
    }

    [Fact]
    public async Task An_empty_number_still_clears_it()
    {
        using var api = new Api(_factory);
        var (email, token) = await MemberAsync(api);

        Assert.True((await api.PatchAsync("/api/auth/phone", new { phone = "+201000000000" }, token)).IsSuccessStatusCode);
        var cleared = await api.PatchAsync("/api/auth/phone", new { phone = (string?)null }, token);
        Assert.True(cleared.IsSuccessStatusCode, await cleared.TextAsync());
        Assert.Null(await WithDbAsync(db => db.Users.IgnoreQueryFilters().Where(u => u.Email == email)
            .Select(u => u.PhoneNumber).FirstAsync()));
    }

    /// <summary>The number the reset code would go to is the one that was saved, so the reset screen can reach it.</summary>
    [Fact]
    public async Task The_saved_number_is_the_one_a_reset_code_goes_to()
    {
        using var api = new Api(_factory);
        var (email, token) = await MemberAsync(api);

        var saved = await api.PatchAsync("/api/auth/phone", new { phone = "0100 000 0123", country = "EG" }, token);
        Assert.True(saved.IsSuccessStatusCode, await saved.TextAsync());

        Assert.True((await api.PostAsync("/api/auth/password/request", new { email })).IsSuccessStatusCode);
        var mail = Directory.GetFiles(_factory.OutboxPath, $"*{email}*").OrderByDescending(File.GetLastWriteTimeUtc).First();
        var message = MimeKit.MimeMessage.Load(mail);
        var text = message.HtmlBody ?? message.TextBody ?? string.Empty;
        var link = System.Text.RegularExpressions.Regex.Match(text, @"token=([A-Za-z0-9_\-]+)").Groups[1].Value;
        Assert.NotEmpty(link);

        var preview = await (await api.GetAsync($"/api/auth/password/reset/{link}")).BodyAsync();
        Assert.True(preview.GetProperty("requiresCode").GetBoolean());
        Assert.Equal("+20•••••••123", preview.GetProperty("phoneHint").GetString());
    }

    /// <summary>
    /// One member for the whole class, made once. Every case here writes the same field on the same person, so a
    /// member each would be eight seats on a plan that sells a fixed number of them, and the workspace in this
    /// harness already runs close to its limit.
    /// </summary>
    /// <summary>
    /// A screen that is not written in English needs the refusal as a rule and its values, not as our sentence: it
    /// writes "a Saudi Arabia number needs 9 digits after +966 and this one has 8" itself, in Arabic, from these.
    /// </summary>
    [Theory]
    [InlineData("01000000000", null, "phone", "no_country_code")]
    [InlineData("050123456", "SA", "phone", "wrong_length")]
    [InlineData("+971501234567", "EG", "phone", "wrong_country")]
    [InlineData("+201000000000", "ZZ", "country", "unknown_country")]
    [InlineData("call me", null, "phone", "not_a_number")]
    [InlineData("+1234567", null, "phone", "bad_length")]
    public async Task Every_refusal_carries_a_code_beside_the_sentence(string typed, string? country, string field, string code)
    {
        using var api = new Api(_factory);
        var (_, token) = await MemberAsync(api);

        var refused = await api.PatchAsync("/api/auth/phone", new { phone = typed, country }, token);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var body = await refused.BodyAsync();

        // The sentence is still there, on the field it is about, word for word what it was.
        Assert.True(body.GetProperty("errors").TryGetProperty(field, out var sentences));
        Assert.False(string.IsNullOrWhiteSpace(sentences[0].GetString()));

        var entry = body.GetProperty("errorCodes").GetProperty(field);
        Assert.Equal(code, entry.GetProperty("code").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Object, entry.GetProperty("params").ValueKind);
    }

    [Fact]
    public async Task The_wrong_length_code_carries_the_country_its_dialling_code_and_both_lengths()
    {
        using var api = new Api(_factory);
        var (_, token) = await MemberAsync(api);

        var refused = await api.PatchAsync("/api/auth/phone", new { phone = "050123456", country = "SA" }, token);
        var body = await refused.BodyAsync();
        Assert.Contains("Saudi Arabia", body.GetProperty("errors").GetProperty("phone")[0].GetString());

        var parameters = body.GetProperty("errorCodes").GetProperty("phone").GetProperty("params");
        Assert.Equal("SA", parameters.GetProperty("country").GetString());
        Assert.Equal("+966", parameters.GetProperty("dialCode").GetString());
        // Every length the country's plan allows, so a screen can say "9" or "9 or 10" without knowing the plan.
        Assert.Equal(1, parameters.GetProperty("expected").GetArrayLength());
        Assert.Equal(9, parameters.GetProperty("expected")[0].GetInt32());
        Assert.Equal(8, parameters.GetProperty("actual").GetInt32());

        // A country whose plan has two lengths says both.
        var egypt = await api.PatchAsync("/api/auth/phone", new { phone = "+20123456", country = "EG" }, token);
        var egyptParams = (await egypt.BodyAsync()).GetProperty("errorCodes").GetProperty("phone").GetProperty("params");
        Assert.Equal(2, egyptParams.GetProperty("expected").GetArrayLength());
        Assert.Equal(9, egyptParams.GetProperty("expected")[0].GetInt32());
        Assert.Equal(10, egyptParams.GetProperty("expected")[1].GetInt32());
        Assert.Equal(6, egyptParams.GetProperty("actual").GetInt32());
    }

    /// <summary>A field error with no code behind it answers exactly as it always did: this is an addition, not a change.</summary>
    [Fact]
    public async Task A_field_error_with_no_code_keeps_the_shape_it_had()
    {
        using var api = new Api(_factory);
        var response = await api.PostAsync("/api/auth/login", new { email = "", password = "" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.BodyAsync();
        Assert.True(body.GetProperty("errors").TryGetProperty("email", out _));
        Assert.False(body.TryGetProperty("errorCodes", out _));
    }

    private async Task<(string Email, string Token)> MemberAsync(Api api)
    {
        if (_member is null)
        {
            var email = $"phone-{Guid.NewGuid():N}@alpha.local";
            var created = await api.PostAsync("/api/admin/users", new
            {
                email, fullName = "Phone Member", password = ApiFactory.MemberPassword, role = "Editor"
            }, _factory.OperatorToken);
            Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
            _member = email;
        }

        var response = await api.PostAsync("/api/auth/login", new { email = _member, password = ApiFactory.MemberPassword });
        Assert.True(response.IsSuccessStatusCode, await response.TextAsync());
        var token = (await response.BodyAsync()).GetProperty("token").GetString()!;

        // The field belongs to the class, not to a case: each one starts from no number, so "nothing was stored"
        // means nothing this case stored.
        Assert.True((await api.PatchAsync("/api/auth/phone", new { phone = (string?)null }, token)).IsSuccessStatusCode);
        return (_member, token);
    }

    private static string? _member;

    private async Task<T> WithDbAsync<T>(Func<AppDbContext, Task<T>> action)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await action(db);
    }
}
