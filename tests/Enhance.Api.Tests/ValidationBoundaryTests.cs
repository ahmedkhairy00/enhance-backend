using System.Net;
using System.Text.Json;
using Enhance.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Step 7: the same rule on both sides, checked at the edges. Each case sends one field at a boundary - one below the
/// minimum, the minimum, the maximum, one above it, empty, whitespace, Arabic text - and asserts the server's answer:
/// an accepted value is a success, a refused one is a 4xx that names the field and carries a reason, and nothing is
/// ever a 500. The rules themselves are one set (RuleSet, published at /api/meta/validation, and the frontend's fallback
/// is gated against it), so this class is about the decisions, not about the constants.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ValidationBoundaryTests
{
    private readonly ApiFactory _factory;

    public ValidationBoundaryTests(ApiFactory factory) => _factory = factory;

    private sealed record Case(string Label, object Body, bool Accepted, string? Field = null);

    /// <summary>The enquiry form is the one public write with every validator on it, so it carries most of the table.</summary>
    private static IEnumerable<Case> EnquiryCases()
    {
        var email = $"boundary-{Guid.NewGuid():N}@example.com";
        object Body(string name, string mail, string? phone = "+201000000000") =>
            new { name, email = mail, phone, message = "Looking for a flat" };

        yield return new Case("name one below the minimum", Body("A", email), false, "name");
        yield return new Case("name at the minimum", Body("Al", email), true);
        yield return new Case("name at the maximum", Body(new string('a', 120), email), true);
        yield return new Case("name one above the maximum", Body(new string('a', 121), email), false, "name");
        yield return new Case("name empty", Body("", email), false, "name");
        yield return new Case("name whitespace only", Body("   ", email), false, "name");
        yield return new Case("name in Arabic", Body("أحمد خيري", email), true);
        yield return new Case("email with no at sign", Body("Ali", "not-an-email"), false, "email");
        yield return new Case("email with no domain dot", Body("Ali", "ali@example"), false, "email");
        yield return new Case("email at the maximum", Body("Ali", new string('a', 254 - "@example.com".Length) + "@example.com"), true);
        yield return new Case("email one above the maximum", Body("Ali", new string('a', 255 - "@example.com".Length) + "@example.com"), false, "email");
        yield return new Case("phone with three digits", Body("Ali", email, "123"), false, "phone");
        yield return new Case("phone international", Body("Ali", email, "+201000000000"), true);
        yield return new Case("phone in Arabic-Indic digits", Body("Ali", email, "+٢٠١٠٠٠٠٠٠٠٠٠"), false, "phone");
    }

    [Fact]
    public async Task Every_boundary_on_the_enquiry_form_gets_the_decision_the_rule_says()
    {
        using var api = new Api(_factory);
        var problems = new List<string>();

        foreach (var test in EnquiryCases())
        {
            var response = await api.PostAsync("/api/leads", test.Body, slug: ApiFactory.AlphaSlug);
            var code = (int)response.StatusCode;
            if (code >= 500) { problems.Add($"{test.Label}: answered {code}"); continue; }

            if (test.Accepted)
            {
                if (code is < 200 or >= 300) problems.Add($"{test.Label}: refused with {code} ({await response.TextAsync()})");
                continue;
            }

            if (code is < 400 or >= 500) { problems.Add($"{test.Label}: accepted with {code}"); continue; }
            var body = await response.BodyAsync();
            if (!body.TryGetProperty("errors", out var errors) || errors.ValueKind != JsonValueKind.Object)
            { problems.Add($"{test.Label}: refused without naming a field ({body})"); continue; }
            if (test.Field is not null && !errors.TryGetProperty(test.Field, out _))
                problems.Add($"{test.Label}: refused but did not name '{test.Field}' ({errors})");
            else if (test.Field is not null && errors.GetProperty(test.Field)[0].GetString() is not { Length: > 0 } reason)
                problems.Add($"{test.Label}: refused '{test.Field}' without a reason");
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public async Task A_status_outside_the_enum_is_refused_by_name_and_a_real_one_is_accepted()
    {
        using var api = new Api(_factory);
        var email = $"boundary-status-{Guid.NewGuid():N}@example.com";
        var created = await api.PostAsync("/api/leads", new { name = "Status Case", email, message = "hello" },
            slug: ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var leadId = (await created.BodyAsync()).GetProperty("id").GetGuid();

        // 'won' and 'lost' are the values the frontend's old fallback offered and the server's LeadStatus has never had.
        foreach (var madeUp in new[] { "won", "lost", "viewing" })
        {
            var refused = await api.PatchAsync($"/api/admin/leads/{leadId}/status", new { status = madeUp }, _factory.OperatorToken);
            Assert.True((int)refused.StatusCode is >= 400 and < 500, $"status '{madeUp}' answered {(int)refused.StatusCode}");
            var body = await refused.BodyAsync();
            Assert.True(body.TryGetProperty("errors", out var errors) && errors.TryGetProperty("status", out _),
                $"status '{madeUp}' was refused without naming the field: {body}");
        }

        foreach (var real in new[] { "new", "contacted", "qualified", "closed", "spam" })
        {
            var accepted = await api.PatchAsync($"/api/admin/leads/{leadId}/status", new { status = real }, _factory.OperatorToken);
            Assert.True(accepted.IsSuccessStatusCode, $"status '{real}' answered {(int)accepted.StatusCode}: {await accepted.TextAsync()}");
        }
    }

    [Fact]
    public async Task A_negative_price_is_refused_by_name_and_a_positive_one_is_accepted()
    {
        using var api = new Api(_factory);
        object Property(decimal price) => new
        {
            title = $"Boundary listing {Guid.NewGuid():N}"[..40],
            description = "A listing created to test one rule.",
            price, type = "apartment", status = "available", bedrooms = 2, bathrooms = 1, areaSqm = 100.0,
            city = "Cairo", district = "New Cairo", isPublished = false, isFeatured = false
        };

        var refused = await api.PostAsync("/api/admin/properties", Property(-1m), _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.True((int)refused.StatusCode is >= 400 and < 500, $"a negative price answered {(int)refused.StatusCode}");
        var body = await refused.BodyAsync();
        Assert.True(body.TryGetProperty("errors", out var errors) && errors.TryGetProperty("price", out _),
            $"a negative price was refused without naming the field: {body}");

        var accepted = await api.PostAsync("/api/admin/properties", Property(1m), _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.True(accepted.IsSuccessStatusCode, await accepted.TextAsync());
    }

    [Fact]
    public async Task A_translation_refusal_names_the_language_and_each_missing_key()
    {
        using var api = new Api(_factory);

        var unknownLanguage = await api.PostAsync("/api/admin/content/translations", new
        {
            translations = new[] { new { languageCode = "zz", @namespace = "site", entityKey = "1", field = "title", value = "x" } }
        }, _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.True((int)unknownLanguage.StatusCode is >= 400 and < 500);
        var languageBody = await unknownLanguage.BodyAsync();
        Assert.True(languageBody.TryGetProperty("errors", out var languageErrors) &&
                    languageErrors.TryGetProperty("languageCode", out _),
            $"an unknown language was refused without naming the field: {languageBody}");

        var missingKeys = await api.PostAsync("/api/admin/content/translations", new
        {
            translations = new[] { new { languageCode = "ar", @namespace = "", entityKey = "", field = "", value = "x" } }
        }, _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.True((int)missingKeys.StatusCode is >= 400 and < 500);
        var keysBody = await missingKeys.BodyAsync();
        Assert.True(keysBody.TryGetProperty("errors", out var keyErrors) &&
                    keyErrors.TryGetProperty("namespace", out _) &&
                    keyErrors.TryGetProperty("entityKey", out _) &&
                    keyErrors.TryGetProperty("field", out _),
            $"missing translation keys were refused without naming them: {keysBody}");
    }

    [Fact]
    public async Task A_viewing_in_the_past_is_refused_by_name()
    {
        using var api = new Api(_factory);
        Guid propertyId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Enhance.Api.Data.AppDbContext>();
            propertyId = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions
                .FirstAsync(System.Linq.Queryable.Select(db.Properties.Where(p => p.IsPublished), p => p.Id));
        }

        var past = await api.PostAsync("/api/viewings", new
        {
            propertyId, name = "Past Slot", email = $"past-{Guid.NewGuid():N}@example.com",
            phone = "+201000000000", startsAt = DateTimeOffset.UtcNow.AddDays(-2), notes = "yesterday"
        }, slug: ApiFactory.AlphaSlug);
        Assert.True((int)past.StatusCode is >= 400 and < 500, $"a past viewing answered {(int)past.StatusCode}");
        var body = await past.BodyAsync();
        Assert.True(body.TryGetProperty("errors", out var errors) && errors.TryGetProperty("startsAt", out _),
            $"a past viewing was refused without naming the field: {body}");
    }
}
