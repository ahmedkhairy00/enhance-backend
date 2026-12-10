using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Features.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Getting back in without an administrator, proved end to end through HTTP:
///
/// the request answers the same thing for an address that has an account and one that does not; the link changes the
/// password once and only inside its thirty minutes; an expired, spent or replaced link is refused and changes
/// nothing; the new password signs in and the old one does not; the link and the code are not in the database in
/// plain text; an account with no number completes on the email alone, and one with a number has to produce the code.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class PasswordResetTests
{
    private readonly ApiFactory _factory;

    public PasswordResetTests(ApiFactory factory) => _factory = factory;

    private const string NewPassword = "Reset-Pass-2026";

    [Fact]
    public async Task The_request_answers_the_same_for_a_real_address_and_an_unknown_one()
    {
        using var api = new Api(_factory);
        var email = await CreateMemberAsync(api, "same-answer");

        var real = await api.PostAsync("/api/auth/password/request", new { email });
        var fake = await api.PostAsync("/api/auth/password/request", new { email = $"nobody-{Guid.NewGuid():N}@alpha.local" });

        Assert.Equal(HttpStatusCode.OK, real.StatusCode);
        Assert.Equal(HttpStatusCode.OK, fake.StatusCode);
        // The whole answer, not just the status: a different body would give the game away just as well.
        Assert.Equal(await real.TextAsync(), await fake.TextAsync());

        // And the real one really did send, so "the same answer" is not "both did nothing".
        Assert.NotEmpty(Directory.GetFiles(_factory.OutboxPath, $"*{email}*"));
    }

    [Fact]
    public async Task A_link_changes_the_password_once_and_only_inside_its_window()
    {
        using var api = new Api(_factory);
        var email = await CreateMemberAsync(api, "once");

        var asked = await api.PostAsync("/api/auth/password/request", new { email, language = "en" });
        Assert.True(asked.IsSuccessStatusCode, await asked.TextAsync());
        var token = TokenFromOutbox(email);

        var preview = await api.GetAsync($"/api/auth/password/reset/{token}");
        Assert.True(preview.IsSuccessStatusCode, await preview.TextAsync());
        var seen = await preview.BodyAsync();
        Assert.Equal(email, seen.GetProperty("email").GetString());
        // No number on this account, so the page must say the email link alone is the whole reset.
        Assert.False(seen.GetProperty("requiresCode").GetBoolean());

        var changed = await api.PostAsync("/api/auth/password/reset", new { token, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);

        // The new password signs in, the old one does not.
        Assert.True((await api.PostAsync("/api/auth/login", new { email, password = NewPassword })).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await api.PostAsync("/api/auth/login", new { email, password = ApiFactory.MemberPassword })).StatusCode);

        // The same link again is refused, and the password it would set is not the one in force.
        var again = await api.PostAsync("/api/auth/password/reset", new { token, newPassword = "Second-Pass-2026" });
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.True((await api.PostAsync("/api/auth/login", new { email, password = NewPassword })).IsSuccessStatusCode);
    }

    [Fact]
    public async Task An_expired_link_is_refused_and_changes_nothing()
    {
        using var api = new Api(_factory);
        var email = await CreateMemberAsync(api, "expired");
        await api.PostAsync("/api/auth/password/request", new { email });
        var token = TokenFromOutbox(email);

        await WithDbAsync(async db =>
        {
            var row = await db.PasswordResetTokens.IgnoreQueryFilters()
                .FirstAsync(t => t.TokenHash == OneTimeSecret.Hash(token));
            row.ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        });

        var refused = await api.PostAsync("/api/auth/password/reset", new { token, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal("reset_link_invalid", (await refused.BodyAsync()).GetProperty("code").GetString());

        // Nothing moved: the password they had still signs in.
        Assert.True((await api.PostAsync("/api/auth/login", new { email, password = ApiFactory.MemberPassword })).IsSuccessStatusCode);
    }

    [Fact]
    public async Task A_second_request_replaces_the_first_link()
    {
        using var api = new Api(_factory);
        var email = await CreateMemberAsync(api, "replaced");

        await api.PostAsync("/api/auth/password/request", new { email });
        var first = TokenFromOutbox(email);
        await Task.Delay(1100);
        await api.PostAsync("/api/auth/password/request", new { email });
        var second = TokenFromOutbox(email);
        Assert.NotEqual(first, second);

        var old = await api.PostAsync("/api/auth/password/reset", new { token = first, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.BadRequest, old.StatusCode);

        var live = await api.PostAsync("/api/auth/password/reset", new { token = second, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.NoContent, live.StatusCode);
    }

    [Fact]
    public async Task The_link_and_the_code_are_never_in_the_database_in_plain_text()
    {
        using var api = new Api(_factory);
        var email = await CreateMemberAsync(api, "hashed");
        await api.PostAsync("/api/auth/password/request", new { email });
        var token = TokenFromOutbox(email);

        var row = await WithDbAsync(async db => await db.PasswordResetTokens.IgnoreQueryFilters()
            .FirstAsync(t => t.TokenHash == OneTimeSecret.Hash(token)));

        Assert.NotEqual(token, row.TokenHash);
        Assert.Equal(OneTimeSecret.Hash(token), row.TokenHash);
        Assert.DoesNotContain(token, row.TokenHash, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_code_is_required_when_the_account_has_a_number()
    {
        using var api = new Api(_factory);
        var email = await CreateMemberAsync(api, "code");
        var token = await SignInAsync(api, email);
        var phone = "+201000000123";

        var saved = await api.PatchAsync("/api/auth/phone", new { phone }, token);
        Assert.True(saved.IsSuccessStatusCode, await saved.TextAsync());

        await api.PostAsync("/api/auth/password/request", new { email });
        var link = TokenFromOutbox(email);

        var preview = await api.GetAsync($"/api/auth/password/reset/{link}");
        var seen = await preview.BodyAsync();
        Assert.True(seen.GetProperty("requiresCode").GetBoolean());
        // The page is told which number, masked, so a person can see the code went to the right phone.
        Assert.Equal("+20•••••••123", seen.GetProperty("phoneHint").GetString());

        var sent = await api.PostAsync("/api/auth/password/code", new { token = link });
        Assert.True(sent.IsSuccessStatusCode, await sent.TextAsync());
        var code = CodeFromSms(phone);
        Assert.Matches("^[0-9]{6}$", code);

        // The code is stored the way the link is: hashed, so the row cannot be read back into a working code.
        var stored = await WithDbAsync(async db => await db.PasswordResetTokens.IgnoreQueryFilters()
            .FirstAsync(t => t.TokenHash == OneTimeSecret.Hash(link)));
        Assert.NotEqual(code, stored.CodeHash);
        Assert.Equal(OneTimeSecret.Hash(code), stored.CodeHash);

        // Without the code the password does not move, whatever else is right about the request.
        var noCode = await api.PostAsync("/api/auth/password/reset", new { token = link, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.BadRequest, noCode.StatusCode);
        Assert.True((await api.PostAsync("/api/auth/login", new { email, password = ApiFactory.MemberPassword })).IsSuccessStatusCode);

        // A wrong code is refused and counted.
        var wrong = await api.PostAsync("/api/auth/password/reset", new { token = link, code = "000000", newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Equal("code_wrong", (await wrong.BodyAsync()).GetProperty("code").GetString());

        // The right one goes through, and the code is not stored as it was typed.
        var right = await api.PostAsync("/api/auth/password/reset", new { token = link, code, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.NoContent, right.StatusCode);
        Assert.True((await api.PostAsync("/api/auth/login", new { email, password = NewPassword })).IsSuccessStatusCode);

        var spent = await WithDbAsync(async db => await db.PasswordResetTokens.IgnoreQueryFilters()
            .FirstAsync(t => t.TokenHash == OneTimeSecret.Hash(link)));
        Assert.NotNull(spent.UsedAt);
        // A spent row keeps no code at all.
        Assert.Null(spent.CodeHash);
    }

    [Fact]
    public async Task A_code_past_its_time_is_refused()
    {
        using var api = new Api(_factory);
        var email = await CreateMemberAsync(api, "code-expired");
        var token = await SignInAsync(api, email);
        var phone = "+201000000124";
        await api.PatchAsync("/api/auth/phone", new { phone }, token);

        await api.PostAsync("/api/auth/password/request", new { email });
        var link = TokenFromOutbox(email);
        await api.PostAsync("/api/auth/password/code", new { token = link });
        var code = CodeFromSms(phone);

        await WithDbAsync(async db =>
        {
            var row = await db.PasswordResetTokens.IgnoreQueryFilters()
                .FirstAsync(t => t.TokenHash == OneTimeSecret.Hash(link));
            row.CodeExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        });

        var refused = await api.PostAsync("/api/auth/password/reset", new { token = link, code, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal("code_expired", (await refused.BodyAsync()).GetProperty("code").GetString());
        Assert.True((await api.PostAsync("/api/auth/login", new { email, password = ApiFactory.MemberPassword })).IsSuccessStatusCode);
    }

    [Fact]
    public async Task A_second_code_inside_a_minute_is_refused()
    {
        using var api = new Api(_factory);
        var email = await CreateMemberAsync(api, "resend");
        var token = await SignInAsync(api, email);
        await api.PatchAsync("/api/auth/phone", new { phone = "+201000000125" }, token);

        await api.PostAsync("/api/auth/password/request", new { email });
        var link = TokenFromOutbox(email);

        Assert.True((await api.PostAsync("/api/auth/password/code", new { token = link })).IsSuccessStatusCode);
        var again = await api.PostAsync("/api/auth/password/code", new { token = link });
        Assert.Equal(HttpStatusCode.TooManyRequests, again.StatusCode);
        Assert.Equal("too_soon", (await again.BodyAsync()).GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_link_belongs_to_one_workspace_and_one_account()
    {
        using var api = new Api(_factory);
        // The beta workspace's owner, reached with no workspace named at all, the way an email link arrives.
        var asked = await api.PostAsync("/api/auth/password/request", new { email = ApiFactory.BetaEmail });
        Assert.True(asked.IsSuccessStatusCode, await asked.TextAsync());
        var token = TokenFromOutbox(ApiFactory.BetaEmail);

        var preview = await api.GetAsync($"/api/auth/password/reset/{token}");
        Assert.True(preview.IsSuccessStatusCode, await preview.TextAsync());
        Assert.Equal(ApiFactory.BetaEmail, (await preview.BodyAsync()).GetProperty("email").GetString());

        // The row carries the beta workspace, so nothing about it can be read from alpha's side of the filter.
        var row = await WithDbAsync(async db => await db.PasswordResetTokens.IgnoreQueryFilters()
            .FirstAsync(t => t.TokenHash == OneTimeSecret.Hash(token)));
        Assert.Equal(_factory.BetaTenantId, row.TenantId);

        var changed = await api.PostAsync("/api/auth/password/reset", new { token, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);

        // The beta owner's password moved; the alpha owner's did not.
        Assert.True((await api.PostAsync("/api/auth/login", new { email = ApiFactory.BetaEmail, password = NewPassword })).IsSuccessStatusCode);
        Assert.True((await api.PostAsync("/api/auth/login", new { email = ApiFactory.AdminEmail, password = ApiFactory.AdminPassword })).IsSuccessStatusCode);

        // Put the shared fixture's account back the way the rest of the suite expects to find it: this workspace and
        // its owner belong to every other test in the run, and a password left changed here would fail them.
        await Task.Delay(1100);
        await api.PostAsync("/api/auth/password/request", new { email = ApiFactory.BetaEmail });
        var restore = await api.PostAsync("/api/auth/password/reset",
            new { token = TokenFromOutbox(ApiFactory.BetaEmail), newPassword = ApiFactory.MemberPassword });
        Assert.Equal(HttpStatusCode.NoContent, restore.StatusCode);
    }

    [Fact]
    public void The_message_the_code_travels_in_is_one_segment_and_names_the_code_early()
    {
        var text = PasswordResetService.SmsText("Enhance", "004213");
        Assert.True(text.Length <= 160, $"the message is {text.Length} characters, which is more than one segment");
        Assert.Contains("004213", text[..30]);
        Assert.DoesNotContain("http", text);
        Assert.DoesNotContain("Reset-Pass", text);
    }

    [Fact]
    public void The_mail_is_written_in_every_language_the_site_runs()
    {
        foreach (var code in new[] { "en", "ar", "es", "de", "fr" })
        {
            var words = PasswordResetText.For(code);
            Assert.False(string.IsNullOrWhiteSpace(words.Subject));
            Assert.Contains("{brand}", words.Subject);
            Assert.False(string.IsNullOrWhiteSpace(words.Heading));
            Assert.False(string.IsNullOrWhiteSpace(words.Button));
        }
        Assert.True(PasswordResetText.For("ar").IsRtl);
        // A language the list does not know still gets a mail rather than an exception.
        Assert.Equal("Reset your password", PasswordResetText.For("ja").Heading);
    }

    // --- the harness -----------------------------------------------------------------------------------------------

    private async Task<string> CreateMemberAsync(Api api, string label)
    {
        var email = $"{label}-{Guid.NewGuid():N}@alpha.local";
        var created = await api.PostAsync("/api/admin/users", new
        {
            email, fullName = $"Reset {label}", password = ApiFactory.MemberPassword, role = "Editor"
        }, _factory.OperatorToken);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        return email;
    }

    private async Task<string> SignInAsync(Api api, string email)
    {
        var response = await api.PostAsync("/api/auth/login", new { email, password = ApiFactory.MemberPassword });
        Assert.True(response.IsSuccessStatusCode, await response.TextAsync());
        return (await response.BodyAsync()).GetProperty("token").GetString()!;
    }

    /// <summary>The link value as it arrived, out of the newest mail to that address.</summary>
    private string TokenFromOutbox(string address)
    {
        var files = Directory.GetFiles(_factory.OutboxPath, $"*{address}*");
        Assert.NotEmpty(files);
        var newest = files.OrderByDescending(File.GetLastWriteTimeUtc).First();
        var message = MimeMessage.Load(newest);
        var body = message.HtmlBody ?? message.TextBody ?? string.Empty;
        var match = Regex.Match(body, @"token=([A-Za-z0-9_\-]+)");
        Assert.True(match.Success, "the reset mail carries no token");
        return match.Groups[1].Value;
    }

    /// <summary>The six digit code as it arrived, out of the newest message to that number.</summary>
    private string CodeFromSms(string phone)
    {
        var folder = _factory.SmsOutboxPath;
        Assert.True(Directory.Exists(folder), "no SMS outbox was written");
        var newest = Directory.GetFiles(folder, $"*{phone}*").OrderByDescending(File.GetLastWriteTimeUtc).First();
        var match = Regex.Match(File.ReadAllText(newest), @"\b([0-9]{6})\b");
        Assert.True(match.Success, "the SMS carries no code");
        return match.Groups[1].Value;
    }

    private async Task<T> WithDbAsync<T>(Func<AppDbContext, Task<T>> action)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await action(db);
    }

    private async Task WithDbAsync(Func<AppDbContext, Task> action)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await action(db);
    }
}
