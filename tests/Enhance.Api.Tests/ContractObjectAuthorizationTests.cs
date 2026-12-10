using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The contract routes carry an id in the path, which is where this class of bug lives: the check is written once in
/// the list handler and forgotten on the routes that take a row's id. So every contract route is called with a real
/// id that belongs to a colleague, by every role that must not reach it, and the same two rules as the other admin
/// routes are asserted: never a 500 (a crash tells the caller the row exists), and for a refused role 403 or 404 with
/// none of the row in the body.
///
/// The frozen document is checked separately, because the print and PDF routes take a document id rather than a
/// contract id, and a document is the one row that carries a person's name and price in a form nobody can edit.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ContractObjectAuthorizationTests
{
    private readonly ApiFactory _factory;

    public ContractObjectAuthorizationTests(ApiFactory factory) => _factory = factory;

    private const string Buyer = "Nadia Farouk";
    private const string EnglishBody =
        "Sale contract {{reference}} between {{sellerName}} and {{buyerName}} for {{unitTitle}}.\n" +
        "Total {{totalAmount}} {{currency}} on {{issueDate}}.";

    private object Payload(Guid propertyId, Guid? ownerId) => new
    {
        propertyId,
        type = "sale",
        status = "draft",
        referenceNumber = (string?)null,
        leadId = (Guid?)null,
        sellerName = "Enhance for Real Estate",
        sellerIdentifier = "CR 12345",
        sellerAddress = "12 Nile Street, Giza",
        sellerRepresentative = "Ahmed Khairy",
        buyerName = Buyer,
        buyerIdentifier = "29001011201234",
        buyerAddress = "6 El Nasr Road, Cairo",
        buyerPhone = "+201000000000",
        totalAmount = 2_500_000m,
        currency = "EGP",
        depositAmount = 250_000m,
        installmentCount = 24,
        installmentAmount = 93_750m,
        paymentTerms = "10% on signing, the balance in 24 quarterly instalments",
        issueDate = "2026-01-17",
        startDate = "2026-02-01",
        endDate = (string?)null,
        ownerId
    };

    private async Task<(Guid Id, string Token)> ColleagueAsync(Api api)
    {
        var email = $"contract-colleague-{Guid.NewGuid():N}@alpha.local";
        var created = await api.PostAsync("/api/admin/users",
            new { email, fullName = "Contract Colleague", password = ApiFactory.MemberPassword, role = "Sales" },
            _factory.OperatorToken);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var id = (await created.BodyAsync()).GetProperty("id").GetGuid();
        var login = await api.PostAsync("/api/auth/login", new { email, password = ApiFactory.MemberPassword });
        return (id, (await login.BodyAsync()).GetProperty("token").GetString()!);
    }

    private async Task<Guid> ContractAsync(Api api, Guid propertyId, Guid ownerId)
    {
        var response = await api.PostAsync("/api/admin/contracts", Payload(propertyId, ownerId), _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.BodyAsync()).GetProperty("id").GetGuid();
    }

    private async Task EnsureTemplateAsync(Api api)
    {
        var written = await api.PutAsync("/api/admin/contracts/template",
            new { languageCode = "en", body = EnglishBody }, _factory.OperatorToken);
        Assert.True(written.IsSuccessStatusCode, await written.TextAsync());
    }

    [Fact]
    public async Task A_colleagues_contract_is_refused_on_every_route_that_takes_its_id()
    {
        using var api = new Api(_factory);
        await EnsureTemplateAsync(api);
        var resources = await _factory.ResourcesAsync();
        var (colleagueId, colleagueToken) = await ColleagueAsync(api);
        var contractId = await ContractAsync(api, resources.AlphaPropertyId, colleagueId);

        // A frozen copy, so the two document routes are called with a real document id as well.
        var rendered = await api.PostAsync($"/api/admin/contracts/{contractId}/documents", new { language = "en" }, _factory.OperatorToken);
        Assert.True(rendered.IsSuccessStatusCode, await rendered.TextAsync());
        var documentId = (await rendered.BodyAsync()).GetProperty("id").GetGuid();

        // The allowed path really works, so a refusal below is not a route that refuses everybody. Checked before the
        // loop, because the loop ends with the delete that takes the row away.
        var read = await api.GetAsync($"/api/admin/contracts/{contractId}", colleagueToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Contains(Buyer, await read.TextAsync());

        var routes = new (string Label, HttpMethod Method, string Path, object? Body)[]
        {
            ("contract get", HttpMethod.Get, $"/api/admin/contracts/{contractId}", null),
            ("contract documents", HttpMethod.Get, $"/api/admin/contracts/{contractId}/documents", null),
            ("contract print", HttpMethod.Get, $"/api/admin/contracts/{contractId}/pdf?lang=en", null),
            ("document get", HttpMethod.Get, $"/api/admin/contracts/documents/{documentId}", null),
            ("document pdf", HttpMethod.Get, $"/api/admin/contracts/documents/{documentId}/pdf", null),
            ("contract freeze", HttpMethod.Post, $"/api/admin/contracts/{contractId}/documents", new { language = "en" }),
            ("contract status", HttpMethod.Patch, $"/api/admin/contracts/{contractId}/status", new { status = "signed" }),
            ("contract put", HttpMethod.Put, $"/api/admin/contracts/{contractId}", Payload(resources.AlphaPropertyId, colleagueId)),
            ("contract owner", HttpMethod.Put, $"/api/admin/contracts/{contractId}/owner", new { ownerId = Guid.Empty }),
            ("contract delete", HttpMethod.Delete, $"/api/admin/contracts/{contractId}", null)
        };

        var roles = new (string Name, string Token, bool Allowed)[]
        {
            ("Admin", _factory.OperatorToken, true),
            ("Manager", _factory.ManagerToken, true),
            ("another Sales", _factory.SalesToken, false),
            ("Editor", _factory.EditorToken, false),
            ("the person it belongs to", colleagueToken, true)
        };

        var violations = new List<string>();
        foreach (var route in routes)
        {
            foreach (var (name, token, allowed) in roles)
            {
                var response = await api.SendAsync(route.Method, route.Path, route.Body, token, ApiFactory.AlphaSlug);
                var text = await response.TextAsync();
                if ((int)response.StatusCode >= 500)
                    violations.Add($"{route.Label} as {name} answered {(int)response.StatusCode}: {text}");
                if (allowed) continue;
                if (response.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.NotFound))
                    violations.Add($"{route.Label} as {name} answered {(int)response.StatusCode}; it must be refused");
                if (text.Contains(Buyer)) violations.Add($"{route.Label} as {name} returned the buyer's name");
            }
        }

        Assert.True(violations.Count == 0, string.Join("; ", violations));

    }

    [Fact]
    public async Task A_frozen_document_cannot_be_read_from_another_workspace_by_its_id()
    {
        using var api = new Api(_factory);
        await EnsureTemplateAsync(api);
        var resources = await _factory.ResourcesAsync();
        var (ownerId, _) = await ColleagueAsync(api);
        var contractId = await ContractAsync(api, resources.AlphaPropertyId, ownerId);
        var rendered = await api.PostAsync($"/api/admin/contracts/{contractId}/documents", new { language = "en" }, _factory.OperatorToken);
        Assert.True(rendered.IsSuccessStatusCode, await rendered.TextAsync());
        var documentId = (await rendered.BodyAsync()).GetProperty("id").GetGuid();

        // The id is real: its own workspace reads it.
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync($"/api/admin/contracts/documents/{documentId}", _factory.OperatorToken, ApiFactory.AlphaSlug)).StatusCode);

        foreach (var path in new[] { $"/api/admin/contracts/documents/{documentId}", $"/api/admin/contracts/documents/{documentId}/pdf" })
        {
            var crossed = await api.GetAsync(path, _factory.BetaAdminToken, ApiFactory.BetaSlug);
            var text = await crossed.TextAsync();
            Assert.Equal(HttpStatusCode.NotFound, crossed.StatusCode);
            Assert.DoesNotContain(Buyer, text);
            Assert.DoesNotContain("2,500,000", text);
        }
    }

    [Fact]
    public async Task A_content_editor_is_refused_the_contract_and_its_paper()
    {
        using var api = new Api(_factory);
        await EnsureTemplateAsync(api);
        var resources = await _factory.ResourcesAsync();
        var (colleagueId, colleagueToken) = await ColleagueAsync(api);
        var contractId = await ContractAsync(api, resources.AlphaPropertyId, colleagueId);

        var rendered = await api.PostAsync($"/api/admin/contracts/{contractId}/documents", new { language = "en" }, _factory.OperatorToken);
        Assert.True(rendered.IsSuccessStatusCode, await rendered.TextAsync());
        var documentId = (await rendered.BodyAsync()).GetProperty("id").GetGuid();

        // A contract names both parties, their identifiers and addresses, and the money. An editor writes the site.
        foreach (var path in new[]
                 {
                     "/api/admin/contracts",
                     $"/api/admin/contracts/{contractId}",
                     $"/api/admin/contracts/{contractId}/documents",
                     $"/api/admin/contracts/{contractId}/pdf?lang=en",
                     $"/api/admin/contracts/documents/{documentId}",
                     $"/api/admin/contracts/documents/{documentId}/pdf"
                 })
        {
            var refused = await api.GetAsync(path, _factory.EditorToken, ApiFactory.AlphaSlug);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.DoesNotContain(Buyer, await refused.TextAsync());
        }

        // The salesperson the contract belongs to still reads it and its paper: a role was closed, not the route.
        var read = await api.GetAsync($"/api/admin/contracts/{contractId}", colleagueToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Contains(Buyer, await read.TextAsync());
        Assert.Equal(HttpStatusCode.OK,
            (await api.GetAsync($"/api/admin/contracts/{contractId}/pdf?lang=en", colleagueToken, ApiFactory.AlphaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await api.GetAsync($"/api/admin/contracts/documents/{documentId}/pdf", colleagueToken, ApiFactory.AlphaSlug)).StatusCode);
    }
}
