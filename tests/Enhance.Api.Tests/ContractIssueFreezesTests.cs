using System.Net;
using System.Text.RegularExpressions;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// An issued contract carries the wording it was issued with.
///
/// <para>Freezing used to happen in two places only - the documents route and the pdf route - so a contract that was
/// issued and never printed had no captured body at all, and its wording followed the template until somebody
/// printed it. Measured on the live pair: CN-2026-0017 was issued and its document list was empty until it was
/// printed. Two people printing the same issued contract on different days could therefore hold different paper, and
/// neither copy said which one was the agreement.</para>
///
/// <para>What this file holds: issuing captures a body in every language the workspace has written one in, printing
/// afterwards returns that same captured body rather than a fresh one, and a contract that has been issued cannot go
/// back to draft - so "re-issue" is not a path the product has. The last of those is asserted rather than assumed,
/// because the alternative reading of the ticket was that a re-issue should capture a second body, and it cannot
/// happen until somebody adds the transition.</para>
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ContractIssueFreezesTests
{
    private readonly ApiFactory _factory;

    public ContractIssueFreezesTests(ApiFactory factory) => _factory = factory;

    private const string Password = "Chosen!Pass1";

    private sealed record Workspace(string Slug, string AdminToken, Guid UnitId);

    private async Task<Workspace> BuildAsync(Api api)
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var adminEmail = $"owner-{tag}@issue-freeze.local";
        var provisioned = await api.PostAsync("/api/platform/workspaces/provision",
            new { companyName = $"Issue freeze {tag}", adminEmail }, _factory.OperatorToken);
        Assert.True(provisioned.IsSuccessStatusCode, await provisioned.TextAsync());
        var slug = (await provisioned.BodyAsync()).GetProperty("slug").GetString()!;

        var mail = Directory.GetFiles(_factory.OutboxPath, $"*{adminEmail}*")
            .OrderByDescending(File.GetLastWriteTimeUtc).First();
        var token = Regex.Match(File.ReadAllText(mail), "/reset/([A-Za-z0-9_-]{20,})").Groups[1].Value;
        Assert.True((await api.PostAsync("/api/auth/password/set", new { token, newPassword = Password })).IsSuccessStatusCode);
        var login = await api.PostAsync("/api/auth/login", new { email = adminEmail, password = Password }, null, slug);
        var adminToken = (await login.BodyAsync()).GetProperty("token").GetString()!;

        var unit = await api.PostAsync("/api/admin/properties", new
        {
            title = "Frozen unit", description = "A unit", type = "villa", status = "available", price = 3_000_000m,
            currency = "EGP", bedrooms = 4, bathrooms = 3, areaSqm = 320.0, city = "Cairo", district = "New Cairo",
            isPublished = true, isFeatured = false, features = new[] { "Garden" }
        }, adminToken, slug);
        Assert.True(unit.IsSuccessStatusCode, await unit.TextAsync());
        return new Workspace(slug, adminToken, (await unit.BodyAsync()).GetProperty("id").GetGuid());
    }

    private const string EnglishBody =
        "This agreement is made on {{issueDate}} between {{sellerName}} and {{buyerName}}.\n" +
        "Unit: {{unitTitle}}. Contract number {{reference}}. Total {{totalAmount}} {{currency}}.";

    private const string ArabicBody =
        "عقد محرر بتاريخ {{issueDate}} بين {{sellerName}} و {{buyerName}}.\n" +
        "الوحدة: {{unitTitle}}. رقم العقد {{reference}}. المبلغ {{totalAmount}} {{currency}}.";

    /// <summary>The workspace's own wording for this paper, in both languages - a contract with no body has nothing to freeze.</summary>
    private static async Task WriteTemplatesAsync(Api api, Workspace workspace)
    {
        foreach (var (language, body) in new[] { ("en", EnglishBody), ("ar", ArabicBody) })
        {
            var saved = await api.PutAsync("/api/admin/contracts/template",
                new { type = "sale", languageCode = language, body }, workspace.AdminToken, workspace.Slug);
            Assert.True(saved.IsSuccessStatusCode, await saved.TextAsync());
        }
    }

    private static object Contract(Guid unitId) => new
    {
        propertyId = unitId,
        type = "sale",
        status = "draft",
        referenceNumber = (string?)null,
        leadId = (Guid?)null,
        sellerName = "Enhance for Real Estate",
        sellerIdentifier = "CR 12345",
        sellerAddress = "12 Nile Street, Giza",
        sellerRepresentative = "Ahmed Khairy",
        buyerName = "Sara Hassan",
        buyerIdentifier = "29001011201234",
        buyerAddress = "6 El Nasr Road, Cairo",
        buyerPhone = "+201000000000",
        totalAmount = 2_500_000m,
        currency = "EGP",
        depositAmount = 250_000m,
        installmentCount = 12,
        installmentAmount = 208_333m,
        paymentTerms = "10% on signing, the balance in 12 quarterly instalments",
        issueDate = "2026-12-21",
        startDate = "2027-01-01",
        endDate = (string?)null,
        ownerId = (Guid?)null
    };

    [Fact]
    public async Task Issuing_a_contract_captures_its_body_and_printing_returns_that_body()
    {
        using var api = new Api(_factory);
        var workspace = await BuildAsync(api);
        await WriteTemplatesAsync(api, workspace);

        var created = await api.PostAsync("/api/admin/contracts", Contract(workspace.UnitId),
            workspace.AdminToken, workspace.Slug);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var contract = await created.BodyAsync();
        var contractId = contract.GetProperty("id").GetGuid();
        var reference = contract.GetProperty("referenceNumber").GetString()!;

        // Nothing is captured while it is a draft: a draft is allowed to change.
        var beforeIssue = await api.GetAsync($"/api/admin/contracts/{contractId}/documents",
            workspace.AdminToken, workspace.Slug);
        Assert.True(beforeIssue.IsSuccessStatusCode, await beforeIssue.TextAsync());
        Assert.Empty((await beforeIssue.BodyAsync()).EnumerateArray());

        var issued = await api.SendAsync(HttpMethod.Patch, $"/api/admin/contracts/{contractId}/status",
            new { status = "issued" }, workspace.AdminToken, workspace.Slug);
        Assert.True(issued.IsSuccessStatusCode, await issued.TextAsync());

        // The body exists now, without anybody printing it, in every language the workspace has wording for.
        var captured = await api.GetAsync($"/api/admin/contracts/{contractId}/documents",
            workspace.AdminToken, workspace.Slug);
        Assert.True(captured.IsSuccessStatusCode, await captured.TextAsync());
        var documents = (await captured.BodyAsync()).EnumerateArray().ToList();
        Assert.NotEmpty(documents);
        Assert.Contains(documents, d => d.GetProperty("languageCode").GetString() == "en");
        Assert.Contains(documents, d => d.GetProperty("languageCode").GetString() == "ar");

        foreach (var document in documents)
        {
            var body = document.GetProperty("body").GetString()!;
            Assert.Contains("Sara Hassan", body);
            Assert.Contains(reference, body);
            Assert.DoesNotContain("{{", body);
            Assert.Equal(1, document.GetProperty("contractVersion").GetInt32());
        }

        // Printing an issued contract returns the captured copy, not a new one: the paper is the one issued.
        foreach (var language in new[] { "en", "ar" })
        {
            var printed = await api.PostAsync($"/api/admin/contracts/{contractId}/documents",
                new { language }, workspace.AdminToken, workspace.Slug);
            Assert.True(printed.IsSuccessStatusCode, await printed.TextAsync());
            var page = await printed.BodyAsync();
            var kept = documents.Single(d => d.GetProperty("languageCode").GetString() == language);
            Assert.Equal(kept.GetProperty("id").GetGuid(), page.GetProperty("id").GetGuid());
            Assert.Equal(kept.GetProperty("body").GetString(), page.GetProperty("body").GetString());
        }
    }

    [Fact]
    public async Task An_issued_contract_cannot_be_reissued_so_it_never_captures_a_second_body()
    {
        using var api = new Api(_factory);
        var workspace = await BuildAsync(api);
        await WriteTemplatesAsync(api, workspace);

        var created = await api.PostAsync("/api/admin/contracts", Contract(workspace.UnitId),
            workspace.AdminToken, workspace.Slug);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var contractId = (await created.BodyAsync()).GetProperty("id").GetGuid();

        var issued = await api.SendAsync(HttpMethod.Patch, $"/api/admin/contracts/{contractId}/status",
            new { status = "issued" }, workspace.AdminToken, workspace.Slug);
        Assert.True(issued.IsSuccessStatusCode, await issued.TextAsync());

        // There is no path from issued back to draft, so a contract cannot be issued twice. The freeze runs on every
        // transition into issued rather than only the first, so if that transition is ever added the capture happens
        // again - but today the guard is what makes "re-issue" unreachable, and this asserts it rather than assuming.
        var backToDraft = await api.SendAsync(HttpMethod.Patch, $"/api/admin/contracts/{contractId}/status",
            new { status = "draft" }, workspace.AdminToken, workspace.Slug);
        Assert.Equal(HttpStatusCode.Conflict, backToDraft.StatusCode);

        var again = await api.SendAsync(HttpMethod.Patch, $"/api/admin/contracts/{contractId}/status",
            new { status = "issued" }, workspace.AdminToken, workspace.Slug);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }
}
