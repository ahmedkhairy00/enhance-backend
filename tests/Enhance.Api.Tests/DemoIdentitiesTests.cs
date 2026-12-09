using System.Net;
using Enhance.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The demo seed leaves a marker a deployed database can be asked about later, and the two things
/// scripts/demo-identities.sql does to a demo account really do stop it signing in.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class DemoIdentitiesTests
{
    private readonly ApiFactory _factory;

    public DemoIdentitiesTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task A_company_called_demo_something_is_not_put_in_the_demo_namespace()
    {
        using var api = new Api(_factory);
        var signup = await api.PostAsync("/api/auth/signup", new
        {
            companyName = "Demo Builders", fullName = "Real Owner",
            email = $"demo-name-{Guid.NewGuid():N}@example.com", password = ApiFactory.MemberPassword
        });
        Assert.True(signup.IsSuccessStatusCode, await signup.TextAsync());
        var slug = (await signup.BodyAsync()).GetProperty("tenantSlug").GetString()!;

        Assert.StartsWith("ws-demo-builders", slug);
        Assert.False(slug.StartsWith(DemoTenantSeed.SlugPrefix, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_disabled_account_cannot_sign_in()
    {
        using var api = new Api(_factory);
        var email = $"disabled-{Guid.NewGuid():N}@alpha.local";
        var created = await api.PostAsync("/api/admin/users",
            new { email, fullName = "Disabled Person", password = ApiFactory.MemberPassword, role = "Sales" }, _factory.OperatorToken);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var id = (await created.BodyAsync()).GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.OK, (await api.PostAsync("/api/auth/login", new { email, password = ApiFactory.MemberPassword })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await api.PatchAsync($"/api/admin/users/{id}/active", new { isActive = false }, _factory.OperatorToken)).StatusCode);

        var refused = await api.PostAsync("/api/auth/login", new { email, password = ApiFactory.MemberPassword });
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Contains("disabled", await refused.TextAsync(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task An_account_whose_password_hash_was_removed_cannot_sign_in()
    {
        using var api = new Api(_factory);
        var email = $"nohash-{Guid.NewGuid():N}@alpha.local";
        var created = await api.PostAsync("/api/admin/users",
            new { email, fullName = "No Hash", password = ApiFactory.MemberPassword, role = "Sales" }, _factory.OperatorToken);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var id = (await created.BodyAsync()).GetProperty("id").GetGuid();

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var user = await db.Users.IgnoreQueryFilters().FirstAsync(u => u.Id == id);
            user.PasswordHash = null;
            await db.SaveChangesAsync();
        }

        var refused = await api.PostAsync("/api/auth/login", new { email, password = ApiFactory.MemberPassword });
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
    }
}
