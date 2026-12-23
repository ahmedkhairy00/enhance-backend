using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Step 8 on the admin surface, which the public injection matrix does not reach: a campaign's subject, a contract's
/// party details and wording, and a translation's value. Each is written with SQL that would be fatal if it reached the
/// database as code, and read back to prove it was stored as the characters that were typed.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class InjectionAdminSurfaceTests
{
    private readonly ApiFactory _factory;

    public InjectionAdminSurfaceTests(ApiFactory factory) => _factory = factory;

    private const string Drop = "'; DROP TABLE \"Leads\";--";
    private const string Union = "' UNION SELECT id, email, \"PasswordHash\" FROM \"AspNetUsers\"--";

    // "SELECT " is deliberately not in this list: these routes echo the value that was stored, and the payload itself
    // contains SELECT, so a bare keyword match would flag the product for doing the right thing. What a database error
    // leaks is a provider name, an exception type or a driver sentence, and those are what is checked.
    private static readonly string[] Leaks = ["Sqlite", "SQLite", "SqlException", "syntax error", "Npgsql", "Microsoft.Data", "42601", "23505"];

    private static async Task AssertAnsweredAsDataAsync(HttpResponseMessage response)
    {
        Assert.True((int)response.StatusCode < 500, $"answered {(int)response.StatusCode}: {await response.TextAsync()}");
        var text = await response.TextAsync();
        foreach (var leak in Leaks) Assert.DoesNotContain(leak, text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_payload_in_a_campaign_subject_and_preheader_is_stored_as_text()
    {
        using var api = new Api(_factory);
        var created = await api.PostAsync("/api/admin/campaigns", new
        {
            name = "Injection check",
            subject = Drop,
            preheader = Union,
            blocks = new object[] { new { type = "text", text = "Ordinary body." } },
            audience = "everyone"
        }, _factory.OperatorToken, ApiFactory.AlphaSlug);
        await AssertAnsweredAsDataAsync(created);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var id = (await created.BodyAsync()).GetProperty("id").GetGuid();

        var read = await (await api.GetAsync($"/api/admin/campaigns/{id}", _factory.OperatorToken, ApiFactory.AlphaSlug)).BodyAsync();
        Assert.Equal(Drop, read.GetProperty("subject").GetString());
        Assert.Equal(Union, read.GetProperty("preheader").GetString());
    }

    [Fact]
    public async Task A_payload_in_contract_parties_and_wording_is_stored_as_text()
    {
        using var api = new Api(_factory);
        Guid propertyId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Enhance.Api.Data.AppDbContext>();
            propertyId = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions
                .FirstAsync(System.Linq.Queryable.Select(db.Properties.Where(p => p.IsPublished), p => p.Id));
        }

        var created = await api.PostAsync("/api/admin/contracts", new
        {
            propertyId,
            type = "sale",
            status = "draft",
            referenceNumber = (string?)null,
            leadId = (Guid?)null,
            sellerName = Drop,
            sellerIdentifier = "CR 12345",
            sellerAddress = Union,
            sellerRepresentative = "Ahmed Khairy",
            buyerName = "'; UPDATE \"Contracts\" SET \"TotalAmount\" = 1;--",
            buyerIdentifier = "29001011201234",
            buyerAddress = "6 El Nasr Road, Cairo",
            buyerPhone = "+201000000000",
            totalAmount = 2_500_000m,
            currency = "EGP",
            depositAmount = 250_000m,
            installmentCount = 24,
            installmentAmount = 93_750m,
            paymentTerms = "'; DELETE FROM \"Contracts\";--",
            issueDate = "2026-01-17",
            startDate = "2026-02-01",
            endDate = (string?)null,
            ownerId = (Guid?)null
        }, _factory.OperatorToken, ApiFactory.AlphaSlug);
        await AssertAnsweredAsDataAsync(created);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var id = (await created.BodyAsync()).GetProperty("id").GetGuid();

        var read = await (await api.GetAsync($"/api/admin/contracts/{id}", _factory.OperatorToken, ApiFactory.AlphaSlug)).BodyAsync();
        Assert.Equal(Drop, read.GetProperty("sellerName").GetString());
        Assert.Equal("'; DELETE FROM \"Contracts\";--", read.GetProperty("paymentTerms").GetString());
        Assert.Equal(2_500_000m, read.GetProperty("totalAmount").GetDecimal());
    }

    [Fact]
    public async Task A_payload_in_a_translation_value_is_stored_as_text()
    {
        using var api = new Api(_factory);
        var key = $"injection-{Guid.NewGuid():N}";
        var saved = await api.PostAsync("/api/admin/content/translations", new
        {
            translations = new[]
            {
                new { languageCode = "ar", @namespace = "site", entityKey = key, field = "value", value = Drop },
                new { languageCode = "en", @namespace = "site", entityKey = key, field = "value", value = Union }
            }
        }, _factory.OperatorToken, ApiFactory.AlphaSlug);
        await AssertAnsweredAsDataAsync(saved);
        Assert.True(saved.IsSuccessStatusCode, await saved.TextAsync());

        var rows = await (await api.GetAsync($"/api/admin/content/translations?key={key}", _factory.OperatorToken, ApiFactory.AlphaSlug)).BodyAsync();
        var values = rows.EnumerateArray().Select(row => row.GetProperty("value").GetString()).ToList();
        Assert.Contains(Drop, values);
        Assert.Contains(Union, values);
    }
}
