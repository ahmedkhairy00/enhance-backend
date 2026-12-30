using System.Net;
using System.Text.RegularExpressions;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// A blank optional field takes the words around it with it.
///
/// <para>Measured on CN-2026-0012 in harness-live, clause 3: the unit had no street address and no project name, and
/// the printed page read "at, Sheikh Zayed, Giza, within the project (the "Unit")" - a comma where the address should
/// be and an empty parenthesis where the project name should be. Any brokerage that leaves an optional field blank
/// hits it, which is most of them, on the one document the product exists to produce.</para>
///
/// <para>Both contracts are printed here and their text written where a person can read it: one whose unit has every
/// optional field blank, one with all of them filled. The assertions are the three ways a naive collapse goes wrong -
/// a doubled separator, a space where punctuation should be, and a bracket left holding nothing - because those are
/// what would replace this defect with a worse one.</para>
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ContractBlankFieldsTests
{
    private readonly ApiFactory _factory;

    public ContractBlankFieldsTests(ApiFactory factory) => _factory = factory;

    private const string Password = "Chosen!Pass1";

    private sealed record Workspace(string Slug, string AdminToken, Guid BareUnitId, Guid FullUnitId);

    private const string Body =
        "1. The Seller lets to the Buyer the unit described below.\n" +
        "3. The unit is at {{unitAddress}}, {{unitDistrict}}, {{unitCity}}, within the project (the \"{{projectName}}\" development), for {{totalAmount}} {{currency}}.\n" +
        "4. The unit is {{unitTitle}}, {{unitBedrooms}} bedrooms and {{unitBathrooms}} bathrooms, {{unitArea}} square metres.";

    private async Task<Workspace> BuildAsync(Api api)
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var adminEmail = $"owner-{tag}@blank-fields.local";
        var provisioned = await api.PostAsync("/api/platform/workspaces/provision",
            new { companyName = $"Blank fields {tag}", adminEmail }, _factory.OperatorToken);
        Assert.True(provisioned.IsSuccessStatusCode, await provisioned.TextAsync());
        var slug = (await provisioned.BodyAsync()).GetProperty("slug").GetString()!;

        var mail = Directory.GetFiles(_factory.OutboxPath, $"*{adminEmail}*")
            .OrderByDescending(File.GetLastWriteTimeUtc).First();
        var token = Regex.Match(File.ReadAllText(mail), "/reset/([A-Za-z0-9_-]{20,})").Groups[1].Value;
        Assert.True((await api.PostAsync("/api/auth/password/set", new { token, newPassword = Password })).IsSuccessStatusCode);
        var login = await api.PostAsync("/api/auth/login", new { email = adminEmail, password = Password }, null, slug);
        var adminToken = (await login.BodyAsync()).GetProperty("token").GetString()!;

        foreach (var (language, body) in new[] { ("en", Body) })
        {
            var saved = await api.PutAsync("/api/admin/contracts/template",
                new { type = "sale", languageCode = language, body }, adminToken, slug);
            Assert.True(saved.IsSuccessStatusCode, await saved.TextAsync());
        }

        // The bare unit: no street address and no project, which is the shape that printed the dangling words.
        var bare = await api.PostAsync("/api/admin/properties", new
        {
            title = "Bare unit", description = "A unit with the optional fields left empty", type = "villa",
            status = "available", price = 2_500_000m, currency = "EGP", bedrooms = 3, bathrooms = 2, areaSqm = 200.0,
            city = "Giza", district = "Sheikh Zayed", isPublished = true, isFeatured = false,
            features = Array.Empty<string>()
        }, adminToken, slug);
        Assert.True(bare.IsSuccessStatusCode, await bare.TextAsync());

        var project = await api.PostAsync("/api/admin/projects", new
        {
            name = "Nile Heights", description = "A development on the coast", city = "Giza", district = "Sheikh Zayed",
            status = "selling", isPublished = true, isFeatured = false
        }, adminToken, slug);
        Assert.True(project.IsSuccessStatusCode, await project.TextAsync());
        var projectId = (await project.BodyAsync()).GetProperty("id").GetGuid();

        var full = await api.PostAsync("/api/admin/properties", new
        {
            title = "Full unit", description = "A unit with every optional field filled", type = "villa",
            status = "available", price = 2_500_000m, currency = "EGP", bedrooms = 4, bathrooms = 3, areaSqm = 320.0,
            address = "12 Nile Street", city = "Giza", district = "Sheikh Zayed", isPublished = true, isFeatured = false,
            projectId, features = new[] { "Garden" }
        }, adminToken, slug);
        Assert.True(full.IsSuccessStatusCode, await full.TextAsync());

        return new Workspace(slug, adminToken,
            (await bare.BodyAsync()).GetProperty("id").GetGuid(),
            (await full.BodyAsync()).GetProperty("id").GetGuid());
    }

    private static object Contract(Guid unitId) => new
    {
        propertyId = unitId, type = "sale", status = "draft", referenceNumber = (string?)null, leadId = (Guid?)null,
        sellerName = "Enhance for Real Estate", sellerIdentifier = "CR 12345", sellerAddress = "12 Nile Street, Giza",
        sellerRepresentative = "Ahmed Khairy", buyerName = "Sara Hassan", buyerIdentifier = "29001011201234",
        buyerAddress = "6 El Nasr Road, Cairo", buyerPhone = "+201000000000", totalAmount = 2_500_000m,
        currency = "EGP", depositAmount = 250_000m, installmentCount = 12, installmentAmount = 208_333m,
        paymentTerms = "10% on signing", issueDate = "2026-12-21", startDate = "2027-01-01", endDate = (string?)null,
        ownerId = (Guid?)null
    };

    private async Task<string> PrintedAsync(Api api, Workspace workspace, Guid unitId)
    {
        var created = await api.PostAsync("/api/admin/contracts", Contract(unitId), workspace.AdminToken, workspace.Slug);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var contractId = (await created.BodyAsync()).GetProperty("id").GetGuid();
        var document = await api.PostAsync($"/api/admin/contracts/{contractId}/documents",
            new { language = "en" }, workspace.AdminToken, workspace.Slug);
        Assert.True(document.IsSuccessStatusCode, await document.TextAsync());
        return (await document.BodyAsync()).GetProperty("body").GetString()!;
    }

    [Fact]
    public async Task A_blank_address_and_a_blank_project_leave_no_dangling_words()
    {
        using var api = new Api(_factory);
        var workspace = await BuildAsync(api);
        var blank = await PrintedAsync(api, workspace, workspace.BareUnitId);
        var filled = await PrintedAsync(api, workspace, workspace.FullUnitId);

        File.WriteAllText("/tmp/contract-blank.txt", blank);
        File.WriteAllText("/tmp/contract-filled.txt", filled);

        // The three ways a collapse goes wrong, asserted on the blank one.
        Assert.DoesNotContain(", ,", blank);
        Assert.DoesNotContain("()", blank);
        Assert.DoesNotContain("\"\"", blank);
        Assert.DoesNotContain("at,", blank);
        Assert.DoesNotContain("  ", blank);
        Assert.DoesNotContain(" .", blank);
        Assert.DoesNotContain(" ,", blank);
        Assert.DoesNotContain("within the project", blank);

        // And the filled one still says everything it said before.
        Assert.Contains("at 12 Nile Street, Sheikh Zayed, Giza", filled);
        Assert.Contains("within the project (the \"Nile Heights\" development)", filled);
        Assert.Contains("2,500,000", filled);
        Assert.DoesNotContain("()", filled);
        Assert.DoesNotContain("  ", filled);
    }
}
