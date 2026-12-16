using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Enhance.Api.Domain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Identity;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The route that creates the first platform owner, and the four things it must never do: work when an owner already
/// exists, work on a wrong key, say which of those two it refused for, or exist at all on a deployment that never
/// configured a key.
///
/// Every test states its own precondition, because the role it adds and removes belongs to the class's one
/// application instance.
/// </summary>
public sealed class FirstOwnerSetupTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _api;

    public FirstOwnerSetupTests(ApiFactory api) => _api = api;

    private sealed record Owner(string Email, string Password);

    private static Owner NewOwner(string name) => new($"{name}@platform.local", "First-Owner-Pass1");

    /// <summary>Takes the platform role off the seeded account, so the platform has no owner at all.</summary>
    private async Task NoOwnerAsync()
    {
        using var scope = _api.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var seeded = await users.FindByEmailAsync(ApiFactory.AdminEmail);
        if (seeded is not null && await users.IsInRoleAsync(seeded, "PlatformOwner"))
            await users.RemoveFromRoleAsync(seeded, "PlatformOwner");
    }

    /// <summary>Puts the seeded owner back, so a test that needs one can rely on it.</summary>
    private async Task WithOwnerAsync()
    {
        using var scope = _api.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var seeded = await users.FindByEmailAsync(ApiFactory.AdminEmail);
        if (seeded is not null && !await users.IsInRoleAsync(seeded, "PlatformOwner"))
            await users.AddToRoleAsync(seeded, "PlatformOwner");
    }

    private static async Task<HttpResponseMessage> SetupAsync(HttpClient client, Owner owner, string? key) =>
        await client.PostAsJsonAsync("/api/setup/first-owner", new { email = owner.Email, password = owner.Password, key });

    private static async Task<HttpStatusCode> LoginAsync(HttpClient client, Owner owner) =>
        (await client.PostAsJsonAsync("/api/auth/login", new { email = owner.Email, password = owner.Password })).StatusCode;

    [Fact]
    public async Task A_platform_that_already_has_an_owner_refuses_even_with_the_right_key()
    {
        await WithOwnerAsync();
        using var client = _api.Client();
        var owner = NewOwner("refused");

        var response = await SetupAsync(client, owner, ApiFactory.FirstOwnerKey);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginAsync(client, owner));
    }

    /// <summary>
    /// What the property really is: an outsider cannot tell from the response whether this deployment already has a
    /// platform owner. The bodies are compared with the trace identifier taken out, because AddProblemDetails stamps a
    /// fresh one on every response and it is not part of the answer. Do not "fix" this back to a byte comparison: two
    /// identical bodies are not something any HTTP response can produce while that stamp is there.
    /// </summary>
    [Fact]
    public async Task An_outsider_cannot_tell_a_wrong_key_from_a_platform_that_already_has_an_owner()
    {
        await WithOwnerAsync();
        using var client = _api.Client();

        var wrongKey = await SetupAsync(client, NewOwner("wrongkey"), "not-the-key");
        var ownerExists = await SetupAsync(client, NewOwner("wrongkey"), ApiFactory.FirstOwnerKey);

        Assert.Equal(HttpStatusCode.Forbidden, wrongKey.StatusCode);
        Assert.Equal(wrongKey.StatusCode, ownerExists.StatusCode);
        Assert.Equal(await AnswerAsync(wrongKey), await AnswerAsync(ownerExists));
    }

    /// <summary>The response as a caller can read it, minus the per-response trace identifier.</summary>
    private static async Task<string> AnswerAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var fields = document.RootElement.EnumerateObject()
            .Where(property => !string.Equals(property.Name, "traceId", StringComparison.OrdinalIgnoreCase))
            .OrderBy(property => property.Name, StringComparer.Ordinal)
            .Select(property => $"{property.Name}={property.Value.GetRawText()}");
        return string.Join("\n", fields);
    }

    [Fact]
    public async Task With_no_owner_the_right_key_creates_one_who_can_sign_in_and_open_the_console()
    {
        await NoOwnerAsync();
        using var client = _api.Client();
        var owner = NewOwner("firstowner");

        var response = await SetupAsync(client, owner, ApiFactory.FirstOwnerKey);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        // The point of the route: the account signs in through the ordinary login, and the platform answers it.
        Assert.Equal(HttpStatusCode.OK, await LoginAsync(client, owner));

        var token = await ApiFactory.TokenAsync(client, owner.Email, owner.Password);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/platform/summary");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        var summary = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, summary.StatusCode);

        await WithOwnerAsync();
    }

    [Fact]
    public async Task With_no_owner_a_wrong_key_creates_nothing()
    {
        await NoOwnerAsync();
        using var client = _api.Client();
        var owner = NewOwner("nobody");

        var response = await SetupAsync(client, owner, "not-the-key");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginAsync(client, owner));
        await WithOwnerAsync();
    }

    [Fact]
    public async Task The_route_does_not_exist_when_no_key_is_configured()
    {
        // A host of its own with the key emptied: the route is not mapped at all, so the answer is the router's 404
        // rather than a refusal from the handler.
        using var api = _api.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?> { ["Setup:FirstOwnerKey"] = "" })));
        using var client = api.CreateClient();

        var response = await SetupAsync(client, NewOwner("absent"), string.Empty);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
