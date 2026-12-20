using System.Net;
using System.Text.Json;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The set-password route's refusal carries a code as well as a sentence.
///
/// <para>This is the third instance of one class: a refusal that names its reason only in an English sentence, so a
/// client in another language can show the sentence and nothing else. The enum refusals and the translation refusals
/// were fixed the same way. The route is the one the operator's provisioning link lands on, so the person reading the
/// refusal is a company's first admin, on their first minute in the product.</para>
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class SetPasswordRefusalTests
{
    private readonly ApiFactory _factory;

    public SetPasswordRefusalTests(ApiFactory factory) => _factory = factory;

    private static string CodeOf(JsonElement body) => body.GetProperty("errorCode").GetString()!;

    [Fact]
    public async Task A_link_that_was_never_issued_is_refused_with_a_code_a_screen_can_say()
    {
        using var api = new Api(_factory);
        var refused = await api.PostAsync("/api/auth/password/set",
            new { token = Enhance.Api.Features.Auth.OneTimeSecret.NewToken(), newPassword = "Chosen!Pass1" });

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var body = await refused.BodyAsync();
        Assert.Equal("reset_link_invalid", CodeOf(body));
        // The sentence stays, because a log and a client that does not translate still read it.
        Assert.Contains("not valid, or it has expired", body.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task An_expired_link_is_refused_with_the_same_code_and_still_names_the_link_not_the_password()
    {
        using var api = new Api(_factory);
        var raw = Enhance.Api.Features.Auth.OneTimeSecret.NewToken();
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var admin = await db.Users.IgnoreQueryFilters().FirstAsync(u => u.Email == ApiFactory.AdminEmail);
            db.PasswordResetTokens.Add(new PasswordResetToken
            {
                TenantId = admin.TenantId,
                UserId = admin.Id,
                TokenHash = Enhance.Api.Features.Auth.OneTimeSecret.Hash(raw),
                CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-40),
                ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1)
            });
            await db.SaveChangesAsync();
        }

        var refused = await api.PostAsync("/api/auth/password/set", new { token = raw, newPassword = "Chosen!Pass1" });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var body = await refused.BodyAsync();
        Assert.Equal("reset_link_invalid", CodeOf(body));
        Assert.Contains("Ask for a new one", body.GetProperty("detail").GetString());

        // Refused means nothing was written: the account still signs in with the password it had.
        var login = await api.PostAsync("/api/auth/login",
            new { email = ApiFactory.AdminEmail, password = "Chosen!Pass1" });
        Assert.NotEqual(HttpStatusCode.OK, login.StatusCode);
    }
}
