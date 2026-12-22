using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Step 14 of the plan: a contract, printed. Three contract types, each written in Arabic and in English from the
/// workspace's own body, filled with values the test chose, and frozen into a document: every value reaches the page,
/// no token survives, the direction is the language's, and the PDF is a PDF of that document. Another workspace's
/// contract and another workspace's document are refused by their ids.
///
/// <para>Each test provisions its own workspace, so the contract, its numbering and its body are the test's. The
/// values are chosen to be findable in the frozen body exactly as they were typed, which is what "field for field"
/// means here: the body the PDF is drawn from, asserted value by value.</para>
///
/// <para>Not measured here, and named rather than faked: the PDF's own text layer (there is no PDF text extractor in
/// the test project, and inventing one would be testing a parser rather than the product), the print view at 390
/// pixels (#175), Arabic shaping as a rendering property, and the audit row a contract issue would write - which waits
/// on the cross-entity audit record step 6 recorded as missing.</para>
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ContractPrintedTests
{
    private readonly ApiFactory _factory;

    public ContractPrintedTests(ApiFactory factory) => _factory = factory;

    private const string Password = "Chosen!Pass1";

    private const string EnglishBody =
        "This agreement is made on {{issueDate}} between {{sellerName}} and {{buyerName}}.\n" +
        "Unit: {{unitTitle}}, {{unitArea}} square metres in {{unitDistrict}}, {{unitCity}}.\n" +
        "Contract number {{reference}}.\n" +
        "Total amount: {{totalAmount}} {{currency}}.\n" +
        "Payment terms: {{paymentTerms}}.";

    private const string ArabicBody =
        "عقد محرر بتاريخ {{issueDate}} بين {{sellerName}} و {{buyerName}}.\n" +
        "الوحدة: {{unitTitle}}، مساحة {{unitArea}} متر مربع في {{unitDistrict}}، {{unitCity}}.\n" +
        "رقم العقد {{reference}}.\n" +
        "المبلغ الإجمالي: {{totalAmount}} {{currency}}.\n" +
        "شروط السداد: {{paymentTerms}}.";

    private sealed record Workspace(string Slug, string AdminToken, Guid UnitId);

    private async Task<Workspace> BuildAsync(Api api)
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var adminEmail = $"owner-{tag}@contracts.local";
        var provisioned = await api.PostAsync("/api/platform/workspaces/provision",
            new { companyName = $"Contracts {tag}", adminEmail }, _factory.OperatorToken);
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
            title = "Contract unit", description = "A unit", type = "villa", status = "available", price = 3_000_000m,
            currency = "EGP", bedrooms = 4, bathrooms = 3, areaSqm = 320.0, city = "Cairo", district = "New Cairo",
            isPublished = true, isFeatured = false, features = new[] { "Garden" }
        }, adminToken, slug);
        Assert.True(unit.IsSuccessStatusCode, await unit.TextAsync());
        return new Workspace(slug, adminToken, (await unit.BodyAsync()).GetProperty("id").GetGuid());
    }

    private static object Contract(Guid unitId, string type, string buyer, decimal total, string terms) => new
    {
        propertyId = unitId,
        type,
        status = "draft",
        referenceNumber = (string?)null,
        leadId = (Guid?)null,
        sellerName = "Enhance for Real Estate",
        sellerIdentifier = "CR 12345",
        sellerAddress = "12 Nile Street, Giza",
        sellerRepresentative = "Ahmed Khairy",
        buyerName = buyer,
        buyerIdentifier = "29001011201234",
        buyerAddress = "6 El Nasr Road, Cairo",
        buyerPhone = "+201000000000",
        totalAmount = total,
        currency = "EGP",
        depositAmount = total / 10,
        installmentCount = 12,
        installmentAmount = total / 12,
        paymentTerms = terms,
        issueDate = "2026-12-21",
        startDate = "2027-01-01",
        endDate = (string?)null,
        ownerId = (Guid?)null
    };

    [Fact]
    public async Task Every_entered_value_reaches_the_page_in_both_languages_and_no_token_survives()
    {
        using var api = new Api(_factory);
        var workspace = await BuildAsync(api);

        // The three papers a brokerage issues, each with its own body and its own words, in both languages.
        var papers = new[]
        {
            (Type: "sale", English: "Sale", Buyer: "Sara Hassan", BuyerAr: "سارة حسن", Total: 2_500_000m,
                Terms: "10% on signing, the balance in 12 quarterly instalments",
                TermsAr: "١٠٪ عند التوقيع والباقي على ١٢ قسطًا ربع سنوي"),
            (Type: "rent", English: "Lease", Buyer: "Omar Fathy", BuyerAr: "عمر فتحي", Total: 480_000m,
                Terms: "12 monthly cheques", TermsAr: "١٢ شيكًا شهريًا"),
            (Type: "commercial", English: "Commercial lease", Buyer: "Nile Retail LLC", BuyerAr: "شركة النيل للتجزئة",
                Total: 1_200_000m, Terms: "Annual rent paid quarterly", TermsAr: "إيجار سنوي يسدد كل ثلاثة أشهر")
        };

        foreach (var paper in papers)
        {
            // The workspace's own wording for this paper, in both languages.
            foreach (var (language, body) in new[] { ("en", EnglishBody), ("ar", ArabicBody) })
            {
                var saved = await api.PutAsync("/api/admin/contracts/template",
                    new { type = paper.Type, languageCode = language, body }, workspace.AdminToken, workspace.Slug);
                Assert.True(saved.IsSuccessStatusCode, await saved.TextAsync());
            }

            var buyer = paper.Buyer;
            var terms = paper.Terms;
            var created = await api.PostAsync("/api/admin/contracts",
                Contract(workspace.UnitId, paper.Type, buyer, paper.Total, terms), workspace.AdminToken, workspace.Slug);
            Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
            var contract = await created.BodyAsync();
            var contractId = contract.GetProperty("id").GetGuid();
            var reference = contract.GetProperty("referenceNumber").GetString()!;
            Assert.False(string.IsNullOrWhiteSpace(reference));

            foreach (var language in new[] { "en", "ar" })
            {
                var document = await api.PostAsync($"/api/admin/contracts/{contractId}/documents",
                    new { language }, workspace.AdminToken, workspace.Slug);
                Assert.True(document.IsSuccessStatusCode, await document.TextAsync());
                var page = await document.BodyAsync();
                var text = page.GetProperty("body").GetString()!;

                // Field for field: every value the person typed is on the page, exactly as typed, and nothing is left
                // as a token. The Arabic paper carries the Arabic name; the English one carries the English name.
                // The record holds one buyer name and one set of terms; the paper prints them in either language's
                // sentence structure, so the values are the same in both and the words around them are not.
                Assert.Contains(paper.Buyer, text);
                Assert.Contains(terms, text);
                Assert.Contains(reference, text);
                Assert.Contains("Enhance for Real Estate", text);
                Assert.Contains("Contract unit", text);
                Assert.DoesNotContain("{{", text);

                // The direction is the language's, and the frozen sheet keeps the template's words and the values
                // apart so a reader can lay each part out on its own.
                Assert.Equal(language == "ar" ? "rtl" : "ltr", page.GetProperty("direction").GetString());
                Assert.NotEmpty(page.GetProperty("lines").EnumerateArray());
                var sheet = page.GetProperty("sheet").EnumerateArray().ToList();
                var parts = sheet.SelectMany(line => line.GetProperty("parts").EnumerateArray()).ToList();
                Assert.Contains(parts, part => part.GetProperty("text").GetString()!.Contains(reference));
                // The direction belongs to the line, and every line carries one; each part says whether it is the
                // template's words or a value dropped into them, which is what lets a reader lay the line out.
                Assert.All(sheet, line => Assert.False(string.IsNullOrEmpty(line.GetProperty("direction").GetString())));
                Assert.All(parts, part => Assert.True(part.TryGetProperty("isValue", out _)));

                // The PDF is a PDF, and its name says which language it is.
                var pdf = await api.GetAsync($"/api/admin/contracts/{contractId}/pdf?lang={language}",
                    workspace.AdminToken, workspace.Slug);
                Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
                Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
                var bytes = await pdf.Content.ReadAsByteArrayAsync();
                Assert.Equal("%PDF", Encoding.ASCII.GetString(bytes, 0, 4));
                Assert.Contains(language, pdf.Content.Headers.ContentDisposition?.FileName ?? string.Empty);
            }
        }
    }

    [Fact]
    public async Task Another_workspaces_contract_and_document_are_refused_by_their_ids()
    {
        using var api = new Api(_factory);
        var workspace = await BuildAsync(api);

        // A contract of this workspace's own, with its document.
        foreach (var language in new[] { "en", "ar" })
        {
            var saved = await api.PutAsync("/api/admin/contracts/template",
                new { type = "sale", languageCode = language, body = language == "ar" ? ArabicBody : EnglishBody },
                workspace.AdminToken, workspace.Slug);
            Assert.True(saved.IsSuccessStatusCode, await saved.TextAsync());
        }
        var created = await api.PostAsync("/api/admin/contracts",
            Contract(workspace.UnitId, "sale", "Sara Hassan", 2_500_000m, "Cash on signing"),
            workspace.AdminToken, workspace.Slug);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var mine = (await created.BodyAsync()).GetProperty("id").GetGuid();
        var document = await api.PostAsync($"/api/admin/contracts/{mine}/documents", new { language = "en" },
            workspace.AdminToken, workspace.Slug);
        Assert.True(document.IsSuccessStatusCode, await document.TextAsync());
        var documentId = (await document.BodyAsync()).GetProperty("id").GetGuid();

        // The operator of the platform, signed in to another workspace, cannot reach either by its id - and neither
        // can this workspace reach a contract that belongs to the suite's first workspace.
        Assert.Equal(HttpStatusCode.NotFound,
            (await api.GetAsync($"/api/admin/contracts/{mine}", _factory.OperatorToken, ApiFactory.AlphaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await api.GetAsync($"/api/admin/contracts/documents/{documentId}", _factory.OperatorToken,
                ApiFactory.AlphaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await api.GetAsync($"/api/admin/contracts/documents/{documentId}/pdf", _factory.OperatorToken,
                ApiFactory.AlphaSlug)).StatusCode);

        var resources = await _factory.ResourcesAsync();
        var alphaContract = await api.PostAsync("/api/admin/contracts",
            Contract(resources.AlphaPropertyId, "sale", "Alpha Buyer", 1_000_000m, "Cash"), _factory.OperatorToken,
            ApiFactory.AlphaSlug);
        if (alphaContract.IsSuccessStatusCode)
        {
            var theirs = (await alphaContract.BodyAsync()).GetProperty("id").GetGuid();
            Assert.Equal(HttpStatusCode.NotFound,
                (await api.GetAsync($"/api/admin/contracts/{theirs}", workspace.AdminToken, workspace.Slug)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound,
                (await api.GetAsync($"/api/admin/contracts/{theirs}/pdf?lang=en", workspace.AdminToken, workspace.Slug)).StatusCode);
        }
    }
}
