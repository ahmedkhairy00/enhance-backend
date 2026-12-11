using System.Net;
using System.Text.Json;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Features.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The owner's door, and the operator's way of opening one for a company.
///
/// An owner is not a workspace user: he works with several companies and belongs to none of them, so his token carries
/// the owner claim and no workspace. These tests hold the two doors apart in both directions, and they hold the one
/// promise that matters about the password: it never comes back out.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class OwnerAuthTests
{
    private readonly ApiFactory _factory;

    public OwnerAuthTests(ApiFactory factory) => _factory = factory;

    private static object Signup(string tag, string password = "Owner!Pass1") => new
    {
        fullName = $"Owner {tag}",
        email = $"owner-{tag}-{Guid.NewGuid().ToString("N")[..6]}@alpha.local",
        phone = "+201000000001",
        password
    };

    [Fact]
    public async Task An_owner_registers_signs_in_and_reads_himself_and_the_hash_never_comes_back()
    {
        using var api = new Api(_factory);
        var tag = Guid.NewGuid().ToString("N")[..6];
        var body = Signup(tag);

        var created = await api.PostAsync("/api/owner/auth/signup", body);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var raw = await created.TextAsync();
        // The promise: no hash, and not the password either, in anything the door answers with.
        Assert.DoesNotContain("passwordHash", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Owner!Pass1", raw);

        var signedUp = await created.BodyAsync();
        var token = signedUp.GetProperty("token").GetString()!;
        var id = signedUp.GetProperty("owner").GetProperty("id").GetGuid();
        Assert.Equal("Unverified", signedUp.GetProperty("owner").GetProperty("status").GetString());

        var me = await api.GetAsync("/api/owner/auth/me", token);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        var meRaw = await me.TextAsync();
        Assert.DoesNotContain("passwordHash", meRaw, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(id, (await me.BodyAsync()).GetProperty("id").GetGuid());

        // The address as typed, whatever its case, is the same account.
        var email = (string)body.GetType().GetProperty("email")!.GetValue(body)!;
        var signin = await api.PostAsync("/api/owner/auth/signin",
            new { email = email.ToUpperInvariant(), password = "Owner!Pass1" });
        Assert.Equal(HttpStatusCode.OK, signin.StatusCode);

        var wrong = await api.PostAsync("/api/owner/auth/signin", new { email, password = "not-the-password" });
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
    }

    [Fact]
    public async Task The_two_doors_refuse_each_other_s_tokens()
    {
        using var api = new Api(_factory);
        var tag = Guid.NewGuid().ToString("N")[..6];
        var created = await api.PostAsync("/api/owner/auth/signup", Signup(tag));
        var ownerToken = (await created.BodyAsync()).GetProperty("token").GetString()!;

        // A company token on an owner route.
        var asCompany = await api.GetAsync("/api/owner/auth/me", _factory.OperatorToken, ApiFactory.AlphaSlug);
        // Signed in, but not an owner: the policy refuses him with 403 rather than pretending he is nobody.
        Assert.Equal(HttpStatusCode.Forbidden, asCompany.StatusCode);

        // An owner token on a company route: refused at the workspace door rather than answered with nobody's data.
        var asOwner = await api.GetAsync("/api/auth/me", ownerToken);
        Assert.NotEqual(HttpStatusCode.OK, asOwner.StatusCode);

        // And on the console read, which is a workspace's own screen.
        var console = await api.GetAsync("/api/platform/page", ownerToken, ApiFactory.AlphaSlug);
        Assert.NotEqual(HttpStatusCode.OK, console.StatusCode);

        // The public listing answers him nothing at all: with an owner on the request and no workspace, the filters
        // that widen for the platform refuse to widen, so there is no workspace whose listings could be listed.
        var properties = await api.GetAsync("/api/properties", ownerToken, ApiFactory.AlphaSlug);
        if (properties.IsSuccessStatusCode)
        {
            var body = await properties.BodyAsync();
            Assert.Equal(0, body.GetProperty("items").GetArrayLength());
        }
    }

    [Fact]
    public async Task An_owner_can_set_a_new_password_from_a_link_and_the_link_works_once()
    {
        using var api = new Api(_factory);
        var tag = Guid.NewGuid().ToString("N")[..6];
        var body = Signup(tag);
        var created = await api.PostAsync("/api/owner/auth/signup", body);
        var ownerId = (await created.BodyAsync()).GetProperty("owner").GetProperty("id").GetGuid();
        var email = (string)body.GetType().GetProperty("email")!.GetValue(body)!;

        // A link, written the way the request route writes one: the raw value only in the mail, the hash in the row.
        var raw = OneTimeSecret.NewToken();
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.OwnerPasswordResetTokens.Add(new OwnerPasswordResetToken
            {
                OwnerAccountId = ownerId,
                TokenHash = OneTimeSecret.Hash(raw),
                CreatedAt = DateTimeOffset.UtcNow,
                ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(30)
            });
            await db.SaveChangesAsync();
        }

        var reset = await api.PostAsync("/api/owner/auth/password/reset",
            new { token = raw, newPassword = "Owner!Pass2" });
        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);

        var signin = await api.PostAsync("/api/owner/auth/signin", new { email, password = "Owner!Pass2" });
        Assert.Equal(HttpStatusCode.OK, signin.StatusCode);

        // Spent on use.
        var again = await api.PostAsync("/api/owner/auth/password/reset",
            new { token = raw, newPassword = "Owner!Pass3" });
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
    }

    [Fact]
    public async Task The_operator_provisions_a_company_once_and_hands_over_a_link_not_a_password()
    {
        using var api = new Api(_factory);
        var tag = Guid.NewGuid().ToString("N")[..6];
        var companyName = $"Provisioned {tag}";
        var adminEmail = $"prov-{tag}@alpha.local";

        var first = await api.PostAsync("/api/platform/workspaces/provision",
            new { companyName, adminEmail }, _factory.OperatorToken);
        Assert.True(first.IsSuccessStatusCode, await first.TextAsync());
        var created = await first.BodyAsync();
        Assert.True(created.GetProperty("created").GetBoolean());
        var workspaceId = created.GetProperty("workspaceId").GetGuid();
        var provisionedBody = await first.TextAsync();
        // No password travels back: what may travel is the one-time link, and only when the mail could not be sent.
        Assert.DoesNotContain("passwordHash", provisionedBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("placeholder", provisionedBody, StringComparison.OrdinalIgnoreCase);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tenant = await db.Tenants.IgnoreQueryFilters().FirstAsync(t => t.Id == workspaceId);
            Assert.Equal(companyName, tenant.Name);

            var admin = await db.Users.IgnoreQueryFilters().FirstAsync(u => u.Email == adminEmail);
            Assert.Equal(workspaceId, admin.TenantId);

            // The link exists and carries no code, which is what tells the set-password route this one needs no second factor.
            var row = await db.PasswordResetTokens.IgnoreQueryFilters()
                .FirstOrDefaultAsync(t => t.UserId == admin.Id && t.CodeHash == null && t.UsedAt == null);
            Assert.NotNull(row);
        }

        // A second call for the same company returns the workspace that is there instead of making another one.
        var second = await api.PostAsync("/api/platform/workspaces/provision",
            new { companyName, adminEmail }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.False((await second.BodyAsync()).GetProperty("created").GetBoolean());

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Equal(1, await db.Tenants.IgnoreQueryFilters().CountAsync(t => t.Name == companyName));
        }

        // Nobody but the operator may run it.
        var refused = await api.PostAsync("/api/platform/workspaces/provision",
            new { companyName = $"Nope {tag}", adminEmail = $"nope-{tag}@alpha.local" }, _factory.ManagerToken);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }

    [Fact]
    public async Task A_provisioning_link_sets_the_first_password_and_a_reset_link_still_needs_its_code()
    {
        using var api = new Api(_factory);
        var tag = Guid.NewGuid().ToString("N")[..6];
        var companyName = $"Firstpass {tag}";
        var adminEmail = $"first-{tag}@alpha.local";

        var provisioned = await api.PostAsync("/api/platform/workspaces/provision",
            new { companyName, adminEmail }, _factory.OperatorToken);
        Assert.True(provisioned.IsSuccessStatusCode, await provisioned.TextAsync());

        Guid userId;
        Guid tenantId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var admin = await db.Users.IgnoreQueryFilters().FirstAsync(u => u.Email == adminEmail);
            userId = admin.Id;
            tenantId = admin.TenantId;
        }

        // A fresh link of the kind provisioning issues: no code on the row.
        var raw = OneTimeSecret.NewToken();
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.PasswordResetTokens.Add(new PasswordResetToken
            {
                TenantId = tenantId,
                UserId = userId,
                TokenHash = OneTimeSecret.Hash(raw),
                CreatedAt = DateTimeOffset.UtcNow,
                ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(30)
            });
            await db.SaveChangesAsync();
        }

        var set = await api.PostAsync("/api/auth/password/set", new { token = raw, newPassword = "Chosen!Pass1" });
        Assert.Equal(HttpStatusCode.NoContent, set.StatusCode);

        var signin = await api.PostAsync("/api/auth/login",
            new { email = adminEmail, password = "Chosen!Pass1" }, null, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, signin.StatusCode);

        var reuse = await api.PostAsync("/api/auth/password/set", new { token = raw, newPassword = "Chosen!Pass2" });
        Assert.Equal(HttpStatusCode.BadRequest, reuse.StatusCode);

        // A row that carries a code is an ordinary reset link and this route refuses it: the code step stays its own.
        var codedRaw = OneTimeSecret.NewToken();
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.PasswordResetTokens.Add(new PasswordResetToken
            {
                TenantId = tenantId,
                UserId = userId,
                TokenHash = OneTimeSecret.Hash(codedRaw),
                CodeHash = OneTimeSecret.Hash("123456"),
                CreatedAt = DateTimeOffset.UtcNow,
                ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(30)
            });
            await db.SaveChangesAsync();
        }
        var coded = await api.PostAsync("/api/auth/password/set", new { token = codedRaw, newPassword = "Chosen!Pass3" });
        Assert.Equal(HttpStatusCode.BadRequest, coded.StatusCode);
    }
}
