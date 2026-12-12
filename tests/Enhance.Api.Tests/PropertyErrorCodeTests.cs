using System.Net;
using System.Text.Json;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The listing refusals a person can trigger, each with the stable code beside its sentence. A screen that is not in
/// English composes its own words from the code and the values; the sentence stays for the log and for a client that
/// only speaks English. These hold the codes that exist today, so renaming one is a deliberate act.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class PropertyErrorCodeTests
{
    private readonly ApiFactory _factory;

    public PropertyErrorCodeTests(ApiFactory factory) => _factory = factory;

    /// The code on one field, from the standard refusal shape.
    private static string? CodeOf(JsonElement body, string field)
    {
        if (!body.TryGetProperty("errorCodes", out var codes)) return null;
        if (!codes.TryGetProperty(field, out var entry)) return null;
        return entry.GetProperty("code").GetString();
    }

    /// The code on a whole refusal, from ApiResults.Coded.
    private static string? RefusalCodeOf(JsonElement body) =>
        body.TryGetProperty("errorCode", out var code) ? code.GetString() : null;

    private static object Listing(string? title = "A flat in Maadi", decimal price = 900_000m) => new
    {
        title,
        description = "Two bedrooms, a balcony",
        price,
        bedrooms = 2,
        bathrooms = 1,
        areaSqm = 110.0,
        city = "Cairo",
        district = "Maadi",
        isPublished = false,
        isFeatured = false
    };

    [Fact]
    public async Task A_listing_with_no_title_answers_with_its_code()
    {
        using var api = new Api(_factory);
        var refused = await api.PostAsync("/api/admin/properties", Listing(title: "  "), _factory.OperatorToken);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var body = await refused.BodyAsync();

        Assert.Contains("Title is required", body.GetProperty("errors").GetProperty("title")[0].GetString()!);
        Assert.Equal("property.title_required", CodeOf(body, "title"));
    }

    [Fact]
    public async Task A_negative_price_answers_with_its_code()
    {
        using var api = new Api(_factory);
        var refused = await api.PostAsync("/api/admin/properties", Listing(price: -1m), _factory.OperatorToken);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var body = await refused.BodyAsync();

        Assert.Contains("cannot be negative", body.GetProperty("errors").GetProperty("price")[0].GetString()!);
        Assert.Equal("property.price_negative", CodeOf(body, "price"));
    }

    [Fact]
    public async Task A_listing_that_is_not_there_answers_with_its_code()
    {
        using var api = new Api(_factory);
        var missing = await api.GetAsync($"/api/admin/properties/{Guid.NewGuid()}", _factory.OperatorToken);

        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("property.not_found", RefusalCodeOf(await missing.BodyAsync()));
    }

    [Fact]
    public async Task The_plan_limit_answers_with_its_code_and_the_numbers_behind_it()
    {
        using var api = new Api(_factory);
        var email = $"codes-{Guid.NewGuid():N}@starter.local";
        var signup = await api.PostAsync("/api/auth/signup", new
        {
            companyName = "Codes Realty", fullName = "Codes Owner", email, password = ApiFactory.MemberPassword
        });
        Assert.True(signup.IsSuccessStatusCode, await signup.TextAsync());
        var token = (await (await api.PostAsync("/api/auth/login", new { email, password = ApiFactory.MemberPassword })).BodyAsync())
            .GetProperty("token").GetString()!;
        var me = await (await api.GetAsync("/api/auth/me", token)).BodyAsync();
        await _factory.MoveTenantToPlanAsync(me.GetProperty("tenant").GetProperty("id").GetGuid(), "starter");

        JsonElement? refusal = null;
        for (var i = 0; i < 60 && refusal is null; i++)
        {
            var attempt = await api.PostAsync("/api/admin/properties", Listing(title: $"Starter Listing {i}"), token);
            if (attempt.IsSuccessStatusCode) continue;
            Assert.Equal(HttpStatusCode.Forbidden, attempt.StatusCode);
            refusal = await attempt.BodyAsync();
        }

        Assert.NotNull(refusal);
        Assert.Equal("plan.limit_reached", RefusalCodeOf(refusal!.Value));
        var parameters = refusal.Value.GetProperty("errorParams");
        Assert.Equal("properties", parameters.GetProperty("resource").GetString());
        Assert.Equal(50, parameters.GetProperty("limit").GetInt32());
        Assert.Equal(50, parameters.GetProperty("used").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(parameters.GetProperty("plan").GetString()));
    }
}
