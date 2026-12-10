using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// A person's address is their login name, so it has to be correctable: before this route existed a typo in an
/// invited account was permanent, because nothing in the application could change one. These tests hold the route
/// to what an admin screen needs: the address moves and the new one signs in, a duplicate is refused rather than
/// written, a manager cannot do it at all, and the workspace owner can correct their own address and still sign in.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class AdminEmailChangeTests
{
    private readonly ApiFactory _factory;

    public AdminEmailChangeTests(ApiFactory factory) => _factory = factory;

    private static async Task<(Guid Id, string Email)> PersonAsync(Api api, ApiFactory factory, string role = "Sales")
    {
        var email = $"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@alpha.local";
        var created = await api.PostAsync("/api/admin/users",
            new { email, fullName = "Rename Me", password = ApiFactory.MemberPassword, role }, factory.OperatorToken);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        return ((await created.BodyAsync()).GetProperty("id").GetGuid(), email);
    }

    private static Task<HttpResponseMessage> SignInAsync(Api api, string email) =>
        api.PostAsync("/api/auth/login", new { email, password = ApiFactory.MemberPassword });

    [Fact]
    public async Task An_admin_changes_an_address_and_the_new_one_signs_in()
    {
        using var api = new Api(_factory);
        var (id, oldEmail) = await PersonAsync(api, _factory);
        var newEmail = $"moved-{Guid.NewGuid():N}@alpha.local";

        var changed = await api.PatchAsync($"/api/admin/users/{id}/email", new { email = newEmail },
            _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal(newEmail, (await changed.BodyAsync()).GetProperty("email").GetString());

        // The old address is nobody's now, and the new one is the login name.
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignInAsync(api, oldEmail)).StatusCode);
        var signedIn = await SignInAsync(api, newEmail);
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
        var token = (await signedIn.BodyAsync()).GetProperty("token").GetString();

        var me = await api.GetAsync("/api/auth/me", token);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.Equal(newEmail, (await me.BodyAsync()).GetProperty("email").GetString());
    }

    [Fact]
    public async Task A_duplicate_address_is_refused_and_the_person_keeps_the_one_they_had()
    {
        using var api = new Api(_factory);
        var (_, firstEmail) = await PersonAsync(api, _factory);
        var (secondId, secondEmail) = await PersonAsync(api, _factory);

        // Same address in different case: the check is on the normalized form, the way the login is.
        var refused = await api.PatchAsync($"/api/admin/users/{secondId}/email",
            new { email = firstEmail.ToUpperInvariant() }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var body = await refused.BodyAsync();
        Assert.True(body.GetProperty("errors").TryGetProperty("email", out var emailErrors), body.ToString());
        Assert.NotEmpty(emailErrors.EnumerateArray());

        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(api, secondEmail)).StatusCode);
    }

    [Fact]
    public async Task A_manager_cannot_change_an_address()
    {
        using var api = new Api(_factory);
        var (id, _) = await PersonAsync(api, _factory);

        var refused = await api.PatchAsync($"/api/admin/users/{id}/email",
            new { email = $"refused-{Guid.NewGuid():N}@alpha.local" }, _factory.ManagerToken);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }

    [Fact]
    public async Task The_owner_changes_their_own_address_and_still_signs_in()
    {
        using var api = new Api(_factory);
        var slug = $"rename{Guid.NewGuid():N}"[..16];
        var ownerEmail = $"{slug}@owner.local";

        var created = await api.PostAsync("/api/platform/workspaces", new
        {
            companyName = "Rename Realty",
            fullName = "Owner One",
            email = ownerEmail,
            password = ApiFactory.MemberPassword
        }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var workspaceSlug = (await created.BodyAsync()).GetProperty("slug").GetString()!;

        var signedIn = await SignInAsync(api, ownerEmail);
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
        var signInBody = await signedIn.BodyAsync();
        var token = signInBody.GetProperty("token").GetString()!;
        var id = signInBody.GetProperty("user").GetProperty("id").GetGuid();

        var newEmail = $"owner-{Guid.NewGuid():N}@owner.local";
        var changed = await api.PatchAsync($"/api/admin/users/{id}/email", new { email = newEmail }, token,
            workspaceSlug);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await SignInAsync(api, ownerEmail)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(api, newEmail)).StatusCode);

        // The session they already held is untouched: an email fix is not a reason to sign somebody out.
        var me = await api.GetAsync("/api/auth/me", token, workspaceSlug);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.Equal(newEmail, (await me.BodyAsync()).GetProperty("email").GetString());
    }
}
