using System.Net;
using System.Text;
using System.Text.Json;
using Enhance.Api.Features.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Contracts, held to the same standard as the rest of the suite: who may create, read, edit, print and export, per
/// role; the object rule inside one workspace; the workspace boundary; a reference number that is unique where it has
/// to be; the recycle bin; and the promise that a printed copy never changes after the fact.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ContractTests
{
    private readonly ApiFactory _factory;

    public ContractTests(ApiFactory factory) => _factory = factory;

    private const string EnglishBody =
        "This sale contract is made on {{issueDate}} between {{sellerName}} and {{buyerName}}.\n" +
        "Unit: {{unitTitle}}, {{unitArea}} square metres in {{unitDistrict}}, {{unitCity}}.\n" +
        "Contract number {{reference}}.\n" +
        "Total amount: {{totalAmount}} {{currency}}.\n" +
        "Deposit: {{depositAmount}} {{currency}}.\n" +
        "Payment terms: {{paymentTerms}}.";

    private const string ArabicBody =
        "عقد بيع محرر بتاريخ {{issueDate}} بين {{sellerName}} و {{buyerName}}.\n" +
        "الوحدة: {{unitTitle}}، مساحة {{unitArea}} متر مربع في {{unitDistrict}}، {{unitCity}}.\n" +
        "رقم العقد {{reference}}.\n" +
        "المبلغ الإجمالي: {{totalAmount}} {{currency}}.\n" +
        "المقدم: {{depositAmount}} {{currency}}.\n" +
        "شروط السداد: {{paymentTerms}}.";

    private static object Payload(Guid propertyId, string? reference = null, decimal total = 2_500_000m,
        string buyer = "Sara Hassan", string type = "sale") => new
    {
        propertyId,
        type,
        status = "draft",
        referenceNumber = reference,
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
        depositAmount = 250_000m,
        installmentCount = 24,
        installmentAmount = 93_750m,
        paymentTerms = "10% on signing, the balance in 24 quarterly instalments",
        issueDate = "2026-01-17",
        startDate = "2026-02-01",
        endDate = (string?)null,
        ownerId = (Guid?)null
    };

    /// <summary>Both languages written the way a workspace writes them: its own words, our placeholders.</summary>
    private async Task EnsureTemplateAsync(Api api, string type = "sale")
    {
        var en = await api.PutAsync("/api/admin/contracts/template", new { type, languageCode = "en", body = EnglishBody }, _factory.OperatorToken);
        Assert.True(en.IsSuccessStatusCode, await en.TextAsync());
        var ar = await api.PutAsync("/api/admin/contracts/template", new { type, languageCode = "ar", body = ArabicBody }, _factory.OperatorToken);
        Assert.True(ar.IsSuccessStatusCode, await ar.TextAsync());
    }

    /// <summary>One body written for one type and language, the way the wording screen writes it.</summary>
    private async Task WriteBodyAsync(Api api, string type, string language, string body)
    {
        var saved = await api.PutAsync("/api/admin/contracts/template",
            new { type, languageCode = language, body }, _factory.OperatorToken);
        Assert.True(saved.IsSuccessStatusCode, await saved.TextAsync());
    }

    private async Task<Guid> CreateAsync(Api api, string token, object? payload = null)
    {
        var resources = await _factory.ResourcesAsync();
        var response = await api.PostAsync("/api/admin/contracts", payload ?? Payload(resources.AlphaPropertyId), token);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.TextAsync());
        return (await response.BodyAsync()).GetProperty("id").GetGuid();
    }

    /// <summary>A second salesperson in the same workspace, so "somebody else's contract" is a real row.</summary>
    private async Task<(Guid Id, string Token)> ColleagueAsync(Api api)
    {
        var email = $"broker-{Guid.NewGuid():N}@alpha.local";
        var created = await api.PostAsync("/api/admin/users",
            new { email, fullName = "Broker Two", password = ApiFactory.MemberPassword, role = "Sales" }, _factory.OperatorToken);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var id = (await created.BodyAsync()).GetProperty("id").GetGuid();
        var login = await api.PostAsync("/api/auth/login", new { email, password = ApiFactory.MemberPassword });
        var token = (await login.BodyAsync()).GetProperty("token").GetString()!;
        return (id, token);
    }

    private static void AssertRefused(HttpResponseMessage response, string what) =>
        Assert.True(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound,
            $"{what} answered {(int)response.StatusCode}; a colleague must not reach it");

    // ---------------------------------------------------------------- the role matrix

    [Fact]
    public async Task A_salesperson_creates_and_works_their_own_contract_end_to_end()
    {
        using var api = new Api(_factory);
        await EnsureTemplateAsync(api);

        var id = await CreateAsync(api, _factory.SalesToken);

        var read = await api.GetAsync($"/api/admin/contracts/{id}", _factory.SalesToken);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        var detail = await read.BodyAsync();
        Assert.Equal("sara hassan", detail.GetProperty("buyerName").GetString()!.ToLowerInvariant());
        Assert.Equal("sale", detail.GetProperty("type").GetString());
        Assert.Equal("draft", detail.GetProperty("status").GetString());
        Assert.True(detail.GetProperty("canEdit").GetBoolean());
        Assert.False(detail.GetProperty("canAssign").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(detail.GetProperty("referenceNumber").GetString()));

        var edited = await api.PutAsync($"/api/admin/contracts/{id}", Payload(detail.GetProperty("propertyId").GetGuid(), total: 2_700_000m), _factory.SalesToken);
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        Assert.Equal(2, (await edited.BodyAsync()).GetProperty("version").GetInt32());

        var printed = await api.PostAsync($"/api/admin/contracts/{id}/documents", new { language = "en" }, _factory.SalesToken);
        Assert.Equal(HttpStatusCode.OK, printed.StatusCode);
        var document = await printed.BodyAsync();
        Assert.Contains("2,700,000", document.GetProperty("body").GetString());
        Assert.Equal("ltr", document.GetProperty("direction").GetString());

        var pdf = await api.GetAsync($"/api/admin/contracts/{id}/pdf?lang=en", _factory.SalesToken);
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
        var bytes = await pdf.Content.ReadAsByteArrayAsync();
        Assert.True(bytes.Length > 1000, $"a contract PDF should carry a page, got {bytes.Length} bytes");
        Assert.Equal("%PDF", Encoding.ASCII.GetString(bytes, 0, 4));

        var status = await api.PatchAsync($"/api/admin/contracts/{id}/status", new { status = "issued" }, _factory.SalesToken);
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        Assert.Equal("issued", (await status.BodyAsync()).GetProperty("status").GetString());
    }

    [Fact]
    public async Task A_salesperson_cannot_open_change_print_or_delete_a_colleagues_contract()
    {
        using var api = new Api(_factory);
        await EnsureTemplateAsync(api);
        var (_, colleagueToken) = await ColleagueAsync(api);
        var theirs = await CreateAsync(api, colleagueToken);

        AssertRefused(await api.GetAsync($"/api/admin/contracts/{theirs}", _factory.SalesToken), "read");
        AssertRefused(await api.PutAsync($"/api/admin/contracts/{theirs}",
            Payload((await _factory.ResourcesAsync()).AlphaPropertyId), _factory.SalesToken), "edit");
        AssertRefused(await api.DeleteAsync($"/api/admin/contracts/{theirs}", _factory.SalesToken), "delete");
        AssertRefused(await api.PostAsync($"/api/admin/contracts/{theirs}/documents", new { language = "en" }, _factory.SalesToken), "print");
        AssertRefused(await api.GetAsync($"/api/admin/contracts/{theirs}/pdf?lang=en", _factory.SalesToken), "export");

        // The list is theirs alone: the colleague's row is not in it.
        var mine = await api.GetAsync("/api/admin/contracts", _factory.SalesToken);
        Assert.Equal(HttpStatusCode.OK, mine.StatusCode);
        var ids = (await mine.BodyAsync()).EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToList();
        Assert.DoesNotContain(theirs, ids);
    }

    [Fact]
    public async Task A_manager_reads_a_team_contract_and_hands_it_to_another_person()
    {
        using var api = new Api(_factory);
        await EnsureTemplateAsync(api);
        var (colleagueId, colleagueToken) = await ColleagueAsync(api);
        var theirs = await CreateAsync(api, colleagueToken);

        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync($"/api/admin/contracts/{theirs}", _factory.ManagerToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync($"/api/admin/contracts/{theirs}/pdf?lang=en", _factory.ManagerToken)).StatusCode);

        var me = (await (await api.GetAsync("/api/auth/me", _factory.SalesToken)).BodyAsync()).GetProperty("id").GetGuid();
        var moved = await api.PutAsync($"/api/admin/contracts/{theirs}/owner", new { ownerId = me }, _factory.ManagerToken);
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);

        // Now it is the salesperson's, and the colleague it was taken from can no longer open it.
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync($"/api/admin/contracts/{theirs}", _factory.SalesToken)).StatusCode);
        AssertRefused(await api.GetAsync($"/api/admin/contracts/{theirs}", colleagueToken), "read after reassignment");

        // Handing a contract out is a manager's move, not a salesperson's.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.PutAsync($"/api/admin/contracts/{theirs}/owner", new { ownerId = colleagueId }, _factory.SalesToken)).StatusCode);
    }

    [Fact]
    public async Task An_admin_sees_every_contract_in_the_workspace()
    {
        using var api = new Api(_factory);
        var (_, colleagueToken) = await ColleagueAsync(api);
        var theirs = await CreateAsync(api, colleagueToken);

        var list = await api.GetAsync("/api/admin/contracts", _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var ids = (await list.BodyAsync()).EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(theirs, ids);
    }

    [Fact]
    public async Task An_editor_writes_the_site_not_a_contract()
    {
        using var api = new Api(_factory);
        var resources = await _factory.ResourcesAsync();
        var response = await api.PostAsync("/api/admin/contracts", Payload(resources.AlphaPropertyId), _factory.EditorToken);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        // The contract body is an admin decision too.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.PutAsync("/api/admin/contracts/template", new { languageCode = "en", body = "x" }, _factory.EditorToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.PutAsync("/api/admin/contracts/template", new { languageCode = "en", body = "x" }, _factory.SalesToken)).StatusCode);
    }

    // ---------------------------------------------------------------- the workspace boundary

    [Fact]
    public async Task A_contract_belongs_to_one_workspace()
    {
        using var api = new Api(_factory);
        var mine = await CreateAsync(api, _factory.OperatorToken);

        // Another workspace's admin, holding a real id, is told the row does not exist rather than that it is forbidden.
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync($"/api/admin/contracts/{mine}", _factory.BetaAdminToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync($"/api/admin/contracts/{mine}/pdf?lang=en", _factory.BetaAdminToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.DeleteAsync($"/api/admin/contracts/{mine}", _factory.BetaAdminToken)).StatusCode);

        // And a unit from the other workspace cannot be the subject of their contract.
        var resources = await _factory.ResourcesAsync();
        var crossed = await api.PostAsync("/api/admin/contracts", Payload(resources.AlphaPropertyId), _factory.BetaAdminToken);
        Assert.Equal(HttpStatusCode.BadRequest, crossed.StatusCode);
        Assert.Contains("propertyId", await crossed.TextAsync());
    }

    // ---------------------------------------------------------------- the reference number

    [Fact]
    public async Task A_reference_number_is_unique_inside_the_workspace_and_free_outside_it()
    {
        using var api = new Api(_factory);
        var resources = await _factory.ResourcesAsync();
        var reference = $"REF-{Guid.NewGuid():N}"[..16].ToUpperInvariant();

        var first = await api.PostAsync("/api/admin/contracts", Payload(resources.AlphaPropertyId, reference), _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(reference, (await first.BodyAsync()).GetProperty("referenceNumber").GetString());

        var duplicate = await api.PostAsync("/api/admin/contracts", Payload(resources.AlphaPropertyId, reference), _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        // The same number in another workspace is a different contract entirely.
        var other = await api.PostAsync("/api/admin/contracts", Payload(resources.BetaPropertyId, reference), _factory.BetaAdminToken);
        Assert.Equal(HttpStatusCode.Created, other.StatusCode);

        // Generated numbers are sequential per workspace and year, and never repeat.
        var generated = await CreateAsync(api, _factory.OperatorToken);
        var number = (await (await api.GetAsync($"/api/admin/contracts/{generated}", _factory.OperatorToken)).BodyAsync())
            .GetProperty("referenceNumber").GetString()!;
        Assert.StartsWith($"CN-{DateTime.UtcNow.Year}-", number);
    }

    // ---------------------------------------------------------------- the recycle bin

    [Fact]
    public async Task A_deleted_contract_waits_in_the_recycle_bin_and_comes_back()
    {
        using var api = new Api(_factory);
        var id = await CreateAsync(api, _factory.OperatorToken);
        var reference = (await (await api.GetAsync($"/api/admin/contracts/{id}", _factory.OperatorToken)).BodyAsync())
            .GetProperty("referenceNumber").GetString()!;

        Assert.Equal(HttpStatusCode.OK, (await api.DeleteAsync($"/api/admin/contracts/{id}?reason=wrong%20unit", _factory.OperatorToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync($"/api/admin/contracts/{id}", _factory.OperatorToken)).StatusCode);

        var bin = await api.GetAsync("/api/admin/deleted", _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, bin.StatusCode);
        var entry = (await bin.BodyAsync()).EnumerateArray()
            .FirstOrDefault(row => row.GetProperty("kind").GetString() == "contract" && row.GetProperty("id").GetGuid() == id);
        Assert.Equal(JsonValueKind.Object, entry.ValueKind);
        Assert.Equal(reference, entry.GetProperty("reference").GetString());

        var restored = await api.PostAsync($"/api/admin/deleted/contract/{id}/restore", new { }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        var back = await api.GetAsync($"/api/admin/contracts/{id}", _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, back.StatusCode);
        Assert.Equal(reference, (await back.BodyAsync()).GetProperty("referenceNumber").GetString());
    }

    // ---------------------------------------------------------------- the wording and the paper

    [Fact]
    public async Task A_printed_contract_does_not_change_when_the_template_or_the_record_changes()
    {
        using var api = new Api(_factory);
        await EnsureTemplateAsync(api);
        var resources = await _factory.ResourcesAsync();
        var id = await CreateAsync(api, _factory.OperatorToken);

        var first = await api.PostAsync($"/api/admin/contracts/{id}/documents", new { language = "en" }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var firstDocument = await first.BodyAsync();
        var documentId = firstDocument.GetProperty("id").GetGuid();
        var body = firstDocument.GetProperty("body").GetString()!;
        Assert.Contains("Enhance for Real Estate", body);
        Assert.DoesNotContain("{{", body);

        // The workspace rewrites its wording afterwards. The copy that was already printed keeps its text.
        var rewritten = await api.PutAsync("/api/admin/contracts/template",
            new { languageCode = "en", body = "REWRITTEN BODY for {{reference}}" }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, rewritten.StatusCode);

        var again = await api.PostAsync($"/api/admin/contracts/{id}/documents", new { language = "en" }, _factory.OperatorToken);
        var againDocument = await again.BodyAsync();
        Assert.Equal(documentId, againDocument.GetProperty("id").GetGuid());
        Assert.Equal(body, againDocument.GetProperty("body").GetString());

        // Changing the record starts a new version, and that is a new document. The old one still reads as it did.
        await EnsureTemplateAsync(api);
        await api.PutAsync($"/api/admin/contracts/{id}", Payload(resources.AlphaPropertyId, total: 3_100_000m), _factory.OperatorToken);
        var third = await api.PostAsync($"/api/admin/contracts/{id}/documents", new { language = "en" }, _factory.OperatorToken);
        var thirdDocument = await third.BodyAsync();
        Assert.NotEqual(documentId, thirdDocument.GetProperty("id").GetGuid());
        Assert.Contains("3,100,000", thirdDocument.GetProperty("body").GetString());
        Assert.Equal(2, thirdDocument.GetProperty("contractVersion").GetInt32());

        var archived = await api.GetAsync($"/api/admin/contracts/documents/{documentId}", _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, archived.StatusCode);
        Assert.Equal(body, (await archived.BodyAsync()).GetProperty("body").GetString());

        var archivedPdf = await api.GetAsync($"/api/admin/contracts/documents/{documentId}/pdf", _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, archivedPdf.StatusCode);

        await EnsureTemplateAsync(api);
    }

    /// <summary>
    /// The ordinary sequence is print the contract, hand it over, then mark it signed. A status change says what the
    /// parties did to the paper, not what the paper says, so it must leave the version and the frozen copy alone.
    /// </summary>
    [Fact]
    public async Task A_status_change_leaves_the_version_and_the_printed_copy_alone()
    {
        using var api = new Api(_factory);
        await EnsureTemplateAsync(api);
        var id = await CreateAsync(api, _factory.OperatorToken);

        var created = await api.GetAsync($"/api/admin/contracts/{id}", _factory.OperatorToken);
        Assert.Equal(1, (await created.BodyAsync()).GetProperty("version").GetInt32());

        var printed = await api.PostAsync($"/api/admin/contracts/{id}/documents", new { language = "en" }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, printed.StatusCode);
        var printedDocument = await printed.BodyAsync();
        var documentId = printedDocument.GetProperty("id").GetGuid();
        var body = printedDocument.GetProperty("body").GetString()!;
        Assert.Equal(1, printedDocument.GetProperty("contractVersion").GetInt32());

        var issued = await api.PatchAsync($"/api/admin/contracts/{id}/status", new { status = "issued" }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, issued.StatusCode);
        Assert.Equal(1, (await issued.BodyAsync()).GetProperty("version").GetInt32());

        // The copy printed before the change is still the copy the screen gets, with the same text.
        var again = await api.PostAsync($"/api/admin/contracts/{id}/documents", new { language = "en" }, _factory.OperatorToken);
        var againDocument = await again.BodyAsync();
        Assert.Equal(documentId, againDocument.GetProperty("id").GetGuid());
        Assert.Equal(body, againDocument.GetProperty("body").GetString());

        var signed = await api.PatchAsync($"/api/admin/contracts/{id}/status", new { status = "signed" }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, signed.StatusCode);
        Assert.Equal(1, (await signed.BodyAsync()).GetProperty("version").GetInt32());

        // And a real change to the record still starts a new version, so the rule only removed the status bump.
        var resources = await _factory.ResourcesAsync();
        var edited = await api.PutAsync($"/api/admin/contracts/{id}", Payload(resources.AlphaPropertyId, total: 3_400_000m), _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        Assert.Equal(2, (await edited.BodyAsync()).GetProperty("version").GetInt32());

        await EnsureTemplateAsync(api);
    }

    [Fact]
    public async Task The_contract_body_is_the_workspaces_own_and_an_unknown_token_is_refused()
    {
        using var api = new Api(_factory);

        var empty = await api.GetAsync("/api/admin/contracts/placeholders", _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, empty.StatusCode);
        var catalogue = await empty.BodyAsync();
        var keys = catalogue.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("key").GetString()).ToList();
        Assert.Contains("reference", keys);
        Assert.Contains("buyerName", keys);
        Assert.Contains("totalAmount", keys);

        var refused = await api.PutAsync("/api/admin/contracts/template",
            new { languageCode = "en", body = "Signed by {{buyerName}} on {{notAPlaceholder}}." }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("notAPlaceholder", await refused.TextAsync());

        // A workspace with no body yet cannot print, and says why instead of producing a blank page.
        var fresh = await api.GetAsync("/api/admin/contracts/template?lang=fr", _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, fresh.StatusCode);
        Assert.Equal(string.Empty, (await fresh.BodyAsync()).GetProperty("body").GetString());

        var id = await CreateAsync(api, _factory.OperatorToken);
        var noBody = await api.PostAsync($"/api/admin/contracts/{id}/documents", new { language = "fr" }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.Conflict, noBody.StatusCode);
    }

    [Fact]
    public async Task An_arabic_contract_is_right_to_left_on_the_page_and_in_the_pdf()
    {
        using var api = new Api(_factory);
        await EnsureTemplateAsync(api);
        var resources = await _factory.ResourcesAsync();
        var id = await CreateAsync(api, _factory.OperatorToken, Payload(resources.AlphaPropertyId, buyer: "سارة حسن"));

        var document = await api.PostAsync($"/api/admin/contracts/{id}/documents", new { language = "ar" }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, document.StatusCode);
        var body = await document.BodyAsync();
        Assert.Equal("rtl", body.GetProperty("direction").GetString());
        Assert.Contains("عقد بيع", body.GetProperty("title").GetString());
        Assert.Contains("سارة حسن", body.GetProperty("body").GetString());
        Assert.DoesNotContain("{{", body.GetProperty("body").GetString());

        var pdf = await api.GetAsync($"/api/admin/contracts/{id}/pdf?lang=ar", _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
        var bytes = await pdf.Content.ReadAsByteArrayAsync();
        Assert.Equal("%PDF", Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Contains("ar", pdf.Content.Headers.ContentDisposition?.FileName ?? string.Empty);
    }

    [Fact]
    public void An_empty_value_takes_its_label_and_its_separator_with_it()
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["buyerName"] = "Sara Hassan",
            ["buyerAddress"] = string.Empty,
            ["buyerPhone"] = string.Empty,
            ["unitAddress"] = string.Empty,
            ["unitCity"] = "Cairo"
        };

        // The label in front of nothing goes, and the comma that joined it to the sentence goes with it.
        Assert.Equal("Second party (the buyer): Sara Hassan.",
            ContractPlaceholders.Plain(ContractPlaceholders.Render(
                "Second party (the buyer): {{buyerName}}, address: {{buyerAddress}}, telephone: {{buyerPhone}}.", values)));
        Assert.Equal("The unit: in Cairo.",
            ContractPlaceholders.Plain(ContractPlaceholders.Render("The unit: address: {{unitAddress}}, in {{unitCity}}.", values)));

        // A line that carried only the empty value disappears instead of printing a label with a hole behind it.
        Assert.Equal("Clause 1", ContractPlaceholders.Plain(ContractPlaceholders.Render("Clause 1\n- Telephone: {{buyerPhone}}", values)));
    }

    [Fact]
    public void An_optional_clause_goes_whole_when_it_has_nothing_to_say()
    {
        var full = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["unitTitle"] = "Apartment A-12",
            ["projectName"] = "The Grove",
            ["unitDistrict"] = "Sheikh Zayed",
            ["agentName"] = "Ahmed Khairy",
            ["workspaceName"] = "Enhance"
        };
        var empty = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["unitTitle"] = "Apartment A-12",
            ["projectName"] = string.Empty,
            ["unitDistrict"] = string.Empty,
            ["agentName"] = string.Empty,
            ["workspaceName"] = "Enhance"
        };
        const string body = "The unit: {{unitTitle}}[[, in {{unitDistrict}}]][[, within {{projectName}}]].\n[[Sold by {{agentName}} — ]]{{workspaceName}}.";

        Assert.Equal("The unit: Apartment A-12, in Sheikh Zayed, within The Grove.\nSold by Ahmed Khairy — Enhance.",
            ContractPlaceholders.Plain(ContractPlaceholders.Render(body, full)));

        // The brackets never reach a printed page, and neither does the comma that introduced the missing clause.
        var printed = ContractPlaceholders.Plain(ContractPlaceholders.Render(body, empty));
        Assert.Equal("The unit: Apartment A-12.\nEnhance.", printed);
        Assert.DoesNotContain("[[", printed);
        Assert.DoesNotContain("]]", printed);
    }

    [Fact]
    public void The_footer_date_follows_the_page_and_carries_no_clock()
    {
        var moment = new DateTimeOffset(2026, 12, 10, 21, 58, 0, TimeSpan.Zero);

        Assert.Equal("10 ديسمبر 2026", ContractPlaceholders.FrozenDate(moment, arabic: true));
        Assert.Equal("10 December 2026", ContractPlaceholders.FrozenDate(moment, arabic: false));
    }

    [Fact]
    public void A_value_is_isolated_where_it_lands_and_an_empty_one_leaves_no_marker()
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["paymentTerms"] = "10% on signing, the balance in 24 quarterly instalments",
            ["buyerPhone"] = string.Empty
        };

        var body = ContractPlaceholders.Render("شروط السداد: {{paymentTerms}}.\nهاتف: {{buyerPhone}}", values);
        var lines = body.Split('\n');

        // The value keeps its own direction and stays where the template put it.
        Assert.Contains($"{ContractPlaceholders.FirstStrongIsolate}{values["paymentTerms"]}{ContractPlaceholders.PopDirectionalIsolate}", lines[0]);

        // An empty value leaves nothing behind: no invisible pair, and no label pointing at the hole it left. A line
        // that carried nothing but that value is not printed at all.
        Assert.Single(lines);
        Assert.DoesNotContain("هاتف", lines[0]);

        var line = ContractPlaceholders.Sheet(body, "rtl")[0];
        Assert.Equal("rtl", line.Direction);
        Assert.Equal(new[] { "شروط السداد: ", values["paymentTerms"], "." }, line.Parts.Select(p => p.Text));
        Assert.Equal(new[] { false, true, false }, line.Parts.Select(p => p.IsValue));

        // The line's direction comes from the words the workspace wrote, not from the value that was dropped in.
        Assert.Equal("rtl", ContractPlaceholders.Direction("الوحدة: ", "ltr"));
        Assert.Equal("ltr", ContractPlaceholders.Direction("Signed by Sara Hassan", "rtl"));
        Assert.Equal("rtl", ContractPlaceholders.Direction("145", "rtl"));
    }

    [Fact]
    public async Task A_frozen_copy_carries_each_value_in_its_own_direction()
    {
        using var api = new Api(_factory);
        await EnsureTemplateAsync(api);
        var resources = await _factory.ResourcesAsync();
        var id = await CreateAsync(api, _factory.OperatorToken, Payload(resources.AlphaPropertyId, buyer: "سارة حسن"));

        var document = await api.PostAsync($"/api/admin/contracts/{id}/documents", new { language = "ar" }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, document.StatusCode);
        var frozen = await document.BodyAsync();
        var body = frozen.GetProperty("body").GetString()!;
        Assert.Contains(ContractPlaceholders.FirstStrongIsolate, body);
        Assert.DoesNotContain("{{", body);

        var sheet = frozen.GetProperty("sheet").EnumerateArray().ToList();
        Assert.Equal(frozen.GetProperty("lines").GetArrayLength(), sheet.Count);

        // The Arabic label stays first and the English terms it filled in follow it, each in its own direction.
        var payment = sheet.Single(line => line.GetProperty("parts").EnumerateArray()
            .Any(part => part.GetProperty("isValue").GetBoolean()
                         && part.GetProperty("text").GetString() == "10% on signing, the balance in 24 quarterly instalments"));
        Assert.Equal("rtl", payment.GetProperty("direction").GetString());
        var parts = payment.GetProperty("parts").EnumerateArray().ToList();
        Assert.StartsWith("شروط السداد", parts[0].GetProperty("text").GetString());
        Assert.False(parts[0].GetProperty("isValue").GetBoolean());
        Assert.True(parts[1].GetProperty("isValue").GetBoolean());
        Assert.Equal("10% on signing, the balance in 24 quarterly instalments", parts[1].GetProperty("text").GetString());

        // The unit line holds an English unit title; the line is still an Arabic line.
        var unitTitle = (await (await api.GetAsync($"/api/admin/contracts/{id}", _factory.OperatorToken))
            .BodyAsync()).GetProperty("unitTitle").GetString();
        Assert.False(string.IsNullOrWhiteSpace(unitTitle));
        var unit = sheet.First(line => line.GetProperty("parts").EnumerateArray()
            .Any(part => part.GetProperty("isValue").GetBoolean()
                         && part.GetProperty("text").GetString() == unitTitle));
        Assert.Equal("rtl", unit.GetProperty("direction").GetString());

        // The same document printed again is the same text, markers and all.
        var again = await api.PostAsync($"/api/admin/contracts/{id}/documents", new { language = "ar" }, _factory.OperatorToken);
        Assert.Equal(body, (await again.BodyAsync()).GetProperty("body").GetString());
    }

    // ---------------------------------------------------------------- the permission component

    [Fact]
    public async Task Each_contract_type_keeps_its_own_wording_in_each_language()
    {
        using var api = new Api(_factory);
        foreach (var type in new[] { "sale", "rent", "commercial" })
            await WriteBodyAsync(api, type, "en", type.ToUpperInvariant() + " wording for {{reference}}");

        foreach (var type in new[] { "sale", "rent", "commercial" })
        {
            var read = await api.GetAsync($"/api/admin/contracts/template?lang=en&type={type}", _factory.OperatorToken);
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            var body = await read.BodyAsync();
            Assert.Equal(type, body.GetProperty("type").GetString());
            Assert.Equal(type.ToUpperInvariant() + " wording for {{reference}}", body.GetProperty("body").GetString());
        }

        // Writing the sale body again leaves the rent and the commercial bodies where they were.
        await WriteBodyAsync(api, "sale", "en", "SALE, rewritten {{reference}}");
        var rent = await api.GetAsync("/api/admin/contracts/template?lang=en&type=rent", _factory.OperatorToken);
        Assert.Contains("RENT wording", (await rent.BodyAsync()).GetProperty("body").GetString());

        // A type the API does not carry is refused rather than quietly read as a sale.
        var unknown = await api.GetAsync("/api/admin/contracts/template?lang=en&type=lease", _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);

        // The shelf lists every type in both paper languages, including the ones that still have no wording.
        var shelf = await api.GetAsync("/api/admin/contracts/templates", _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, shelf.StatusCode);
        var rows = (await shelf.BodyAsync()).EnumerateArray().ToList();
        Assert.Equal(6, rows.Count);
        var saleEn = rows.Single(r => r.GetProperty("type").GetString() == "sale"
                                      && r.GetProperty("languageCode").GetString() == "en");
        Assert.Equal("SALE, rewritten {{reference}}".Length, saleEn.GetProperty("length").GetInt32());
        foreach (var row in rows)
            Assert.Contains(row.GetProperty("type").GetString()!, new[] { "sale", "rent", "commercial" });
    }

    /// <summary>
    /// The paper a customer signs carries the company they are dealing with, not the software.
    ///
    /// The letterhead and the {{workspaceName}} placeholder read the workspace's own name; the product's name is the
    /// last resort for a workspace whose row has no name at all, which no real workspace is.
    /// </summary>
    [Fact]
    public async Task The_letterhead_carries_the_workspace_s_name_and_not_the_product_s()
    {
        using var api = new Api(_factory);
        var original = await RenameWorkspaceAsync("Nile Brokers");
        try
        {
            await WriteBodyAsync(api, "sale", "en", "Made by {{workspaceName}} for {{buyerName}}.");
            var id = await CreateAsync(api, _factory.SalesToken);

            var printed = await api.PostAsync($"/api/admin/contracts/{id}/documents", new { language = "en" },
                _factory.SalesToken);
            Assert.Equal(HttpStatusCode.OK, printed.StatusCode);
            var body = (await printed.BodyAsync()).GetProperty("body").GetString()!;

            Assert.Contains("Nile Brokers", body);
            Assert.DoesNotContain("Enhance", body);
        }
        finally
        {
            await RenameWorkspaceAsync(original);
        }
    }

    /// <summary>The workspace's own name, which is what a letterhead reads. Put back by the caller.</summary>
    private async Task<string> RenameWorkspaceAsync(string name)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Enhance.Api.Data.AppDbContext>();
        var tenant = await db.Tenants.IgnoreQueryFilters().FirstAsync(t => t.Id == _factory.AlphaTenantId);
        var before = tenant.Name;
        tenant.Name = name;
        await db.SaveChangesAsync();
        return before;
    }

    [Fact]
    public async Task An_arabic_contract_writes_its_currency_and_its_dates_in_arabic()
    {
        using var api = new Api(_factory);
        await EnsureTemplateAsync(api);
        var id = await CreateAsync(api, _factory.SalesToken);

        var printed = await api.PostAsync($"/api/admin/contracts/{id}/documents", new { language = "ar" },
            _factory.SalesToken);
        Assert.Equal(HttpStatusCode.OK, printed.StatusCode);
        var document = await printed.BodyAsync();
        var body = document.GetProperty("body").GetString()!;

        Assert.Equal("rtl", document.GetProperty("direction").GetString());
        Assert.Contains("ج.م", body);
        Assert.DoesNotContain("EGP", body);
        // A month name in Arabic, not "January" inside an Arabic sentence.
        Assert.DoesNotContain("January", body);

    }

    [Fact]
    public async Task A_contract_prints_the_wording_of_its_own_type()
    {
        using var api = new Api(_factory);
        var resources = await _factory.ResourcesAsync();
        await WriteBodyAsync(api, "sale", "en", "SALE FORM {{reference}} for {{buyerName}}");
        await WriteBodyAsync(api, "rent", "en", "RENT FORM {{reference}} for {{buyerName}}");
        await WriteBodyAsync(api, "commercial", "en", "COMMERCIAL LEASE {{reference}} for {{buyerName}}");

        var cases = new[]
        {
            (Type: "sale", Body: "SALE FORM", Title: "Sale contract"),
            (Type: "rent", Body: "RENT FORM", Title: "Rent contract"),
            (Type: "commercial", Body: "COMMERCIAL LEASE", Title: "Commercial lease")
        };

        foreach (var item in cases)
        {
            var id = await CreateAsync(api, _factory.OperatorToken, Payload(resources.AlphaPropertyId, type: item.Type));
            var printed = await api.PostAsync($"/api/admin/contracts/{id}/documents", new { language = "en" }, _factory.OperatorToken);
            Assert.Equal(HttpStatusCode.OK, printed.StatusCode);
            var document = await printed.BodyAsync();
            Assert.StartsWith(item.Body, document.GetProperty("body").GetString()!);
            Assert.StartsWith(item.Title, document.GetProperty("title").GetString()!);
            Assert.DoesNotContain("{{", document.GetProperty("body").GetString()!);

            var pdf = await api.GetAsync($"/api/admin/contracts/{id}/pdf?lang=en", _factory.OperatorToken);
            Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
        }

        // The Arabic paper takes the Arabic body of the record's own type, right to left, and its title says so.
        await WriteBodyAsync(api, "commercial", "ar", "عقد إيجار تجاري رقم {{reference}} بين {{sellerName}} و {{buyerName}}");
        var commercialId = await CreateAsync(api, _factory.OperatorToken, Payload(resources.AlphaPropertyId, type: "commercial"));
        var arabic = await api.PostAsync($"/api/admin/contracts/{commercialId}/documents", new { language = "ar" }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, arabic.StatusCode);
        var arabicDocument = await arabic.BodyAsync();
        Assert.StartsWith("عقد إيجار تجاري رقم", arabicDocument.GetProperty("body").GetString()!);
        Assert.Equal("rtl", arabicDocument.GetProperty("direction").GetString());
        Assert.Contains("عقد إيجار تجاري", arabicDocument.GetProperty("title").GetString()!);
        Assert.DoesNotContain("{{", arabicDocument.GetProperty("body").GetString()!);

        var arabicPdf = await api.GetAsync($"/api/admin/contracts/{commercialId}/pdf?lang=ar", _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, arabicPdf.StatusCode);
    }

    [Fact]
    public async Task A_type_with_no_wording_is_refused_and_the_refusal_names_it()
    {
        using var api = new Api(_factory);
        var resources = await _factory.ResourcesAsync();
        await WriteBodyAsync(api, "sale", "en", "SALE FORM {{reference}}");

        // A commercial contract, and this workspace has written no commercial body in French.
        var id = await CreateAsync(api, _factory.OperatorToken, Payload(resources.AlphaPropertyId, type: "commercial"));
        var refused = await api.PostAsync($"/api/admin/contracts/{id}/documents", new { language = "fr" }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var detail = await refused.TextAsync();
        Assert.Contains("commercial", detail);
        Assert.Contains("fr", detail);

        // The PDF refuses the same way instead of producing a blank page.
        var pdf = await api.GetAsync($"/api/admin/contracts/{id}/pdf?lang=fr", _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.Conflict, pdf.StatusCode);
    }

    [Fact]
    public async Task Switching_the_contracts_component_off_is_a_refusal_from_the_api()
    {
        using var api = new Api(_factory);
        var id = await CreateAsync(api, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/admin/contracts", _factory.ManagerToken)).StatusCode);

        var off = await api.PutAsync("/api/admin/permissions/role/Manager/admin.contracts", new { isVisible = false }, _factory.OperatorToken);
        Assert.True(off.IsSuccessStatusCode, await off.TextAsync());
        try
        {
            var refused = await api.GetAsync("/api/admin/contracts", _factory.ManagerToken);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Contains("admin.contracts", await refused.TextAsync());
            Assert.Equal(HttpStatusCode.Forbidden, (await api.GetAsync($"/api/admin/contracts/{id}", _factory.ManagerToken)).StatusCode);
        }
        finally
        {
            await api.DeleteAsync("/api/admin/permissions/role/Manager/admin.contracts", _factory.OperatorToken);
        }

        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/admin/contracts", _factory.ManagerToken)).StatusCode);
    }

    [Fact]
    public async Task The_contract_component_is_in_the_catalogue_an_admin_switches()
    {
        using var api = new Api(_factory);
        var catalogue = await api.GetAsync("/api/admin/permissions/catalogue", _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, catalogue.StatusCode);
        var text = await catalogue.TextAsync();
        Assert.Contains("admin.contracts", text);
        Assert.Contains("Contracts", text);
    }
}
