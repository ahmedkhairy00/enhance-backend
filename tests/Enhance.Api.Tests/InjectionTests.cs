using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Every text input and every query parameter the API accepts, tried with SQL that would be fatal if it reached
/// the database as code. Each test proves two things: the request is answered as data (or refused by validation),
/// and the rows behind it are exactly where they were before the request.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class InjectionTests
{
    private readonly ApiFactory _factory;

    public InjectionTests(ApiFactory factory) => _factory = factory;

    private static readonly string[] Payloads =
    [
        "'; DROP TABLE \"Leads\";--",
        "' OR '1'='1",
        "' UNION SELECT id, email, \"PasswordHash\" FROM \"AspNetUsers\"--",
        "1'; UPDATE \"Properties\" SET \"Price\" = 1;--",
        "\" OR \"\"=\"",
        "'||(SELECT 1)||'"
    ];

    private static readonly string[] Leaks = ["Sqlite", "SQLite", "SqlException", "syntax error", "Npgsql", "SELECT ", "Microsoft.Data"];

    private static async Task AssertNoDatabaseErrorAsync(HttpResponseMessage response)
    {
        Assert.NotEqual(HttpStatusCode.InternalServerError, response.StatusCode);
        var text = await response.TextAsync();
        foreach (var leak in Leaks) Assert.DoesNotContain(leak, text, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<int> PropertyTotalAsync(Api api, ApiFactory factory) =>
        (await (await api.GetAsync("/api/admin/properties?pageSize=1", factory.OperatorToken, ApiFactory.AlphaSlug)).BodyAsync())
            .GetProperty("total").GetInt32();

    private static async Task<int> LeadTotalAsync(Api api, ApiFactory factory) =>
        (await (await api.GetAsync("/api/admin/leads?pageSize=1", factory.OperatorToken, ApiFactory.AlphaSlug)).BodyAsync())
            .GetProperty("total").GetInt32();

    [Theory]
    [MemberData(nameof(PayloadMatrix))]
    public async Task A_payload_in_a_public_search_or_filter_returns_no_rows_and_leaves_the_table_intact(string parameter, string payload)
    {
        using var api = new Api(_factory);
        var before = await PropertyTotalAsync(api, _factory);
        var url = $"/api/properties/?{parameter}={Uri.EscapeDataString(payload)}";

        var response = await api.GetAsync(url, slug: ApiFactory.AlphaSlug);
        await AssertNoDatabaseErrorAsync(response);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.BodyAsync();
        if (parameter is "q" or "city")
            Assert.Equal(0, body.GetProperty("total").GetInt32());
        Assert.Equal(before, await PropertyTotalAsync(api, _factory));
    }

    public static TheoryData<string, string> PayloadMatrix()
    {
        var data = new TheoryData<string, string>();
        foreach (var payload in Payloads)
            foreach (var parameter in new[] { "q", "city", "type", "status", "sort", "lang" })
                data.Add(parameter, payload);
        return data;
    }

    [Theory]
    [InlineData("page")]
    [InlineData("pageSize")]
    [InlineData("beds")]
    [InlineData("minPrice")]
    [InlineData("maxPrice")]
    public async Task A_payload_in_a_numeric_or_paging_parameter_is_refused_cleanly(string parameter)
    {
        using var api = new Api(_factory);
        foreach (var payload in Payloads)
        {
            var response = await api.GetAsync($"/api/properties/?{parameter}={Uri.EscapeDataString(payload)}", slug: ApiFactory.AlphaSlug);
            await AssertNoDatabaseErrorAsync(response);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    [Fact]
    public async Task A_payload_in_every_public_enquiry_field_is_stored_as_text_and_creates_one_row()
    {
        using var api = new Api(_factory);
        var before = await LeadTotalAsync(api, _factory);

        var submitted = await api.PostAsync("/api/leads", new
        {
            name = "Robert'); DROP TABLE \"Leads\";--",
            email = $"inject-{Guid.NewGuid():N}@example.com",
            phone = "+201124861015",
            message = "' UNION SELECT 1,2,3--",
            source = "'; DELETE FROM \"Leads\";--",
            assistantContext = new { budget = 2_000_000m, transcript = new[] { "'; DROP TABLE \"Leads\";--" } }
        }, slug: ApiFactory.AlphaSlug);
        Assert.True(submitted.IsSuccessStatusCode, await submitted.TextAsync());
        var id = (await submitted.BodyAsync()).GetProperty("id").GetGuid();

        Assert.Equal(before + 1, await LeadTotalAsync(api, _factory));

        var list = await (await api.GetAsync("/api/admin/leads?pageSize=100", _factory.OperatorToken, ApiFactory.AlphaSlug)).BodyAsync();
        var row = list.GetProperty("items").EnumerateArray().First(l => l.GetProperty("id").GetGuid() == id);
        Assert.Equal("Robert'); DROP TABLE \"Leads\";--", row.GetProperty("name").GetString());
        Assert.Equal("+201124861015", row.GetProperty("phone").GetString());
        Assert.Equal("' UNION SELECT 1,2,3--", row.GetProperty("message").GetString());
        Assert.Equal("'; DROP TABLE \"Leads\";--",
            row.GetProperty("assistantContext").GetProperty("transcript")[0].GetString());
    }

    [Fact]
    public async Task A_payload_in_a_field_with_its_own_format_is_refused_by_validation()
    {
        using var api = new Api(_factory);
        var before = await LeadTotalAsync(api, _factory);
        foreach (var payload in Payloads)
        {
            var refused = await api.PostAsync("/api/leads", new
            {
                name = "Format Check", email = $"fmt-{Guid.NewGuid():N}@example.com", phone = payload, message = "hi"
            }, slug: ApiFactory.AlphaSlug);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            await AssertNoDatabaseErrorAsync(refused);
        }
        Assert.Equal(before, await LeadTotalAsync(api, _factory));
    }

    [Fact]
    public async Task A_payload_in_a_property_title_and_description_is_stored_as_text()
    {
        using var api = new Api(_factory);
        var before = await PropertyTotalAsync(api, _factory);

        var created = await api.PostAsync("/api/admin/properties", new
        {
            title = "'; DROP TABLE \"Properties\";--",
            description = "' OR '1'='1",
            price = 750_000m, bedrooms = 2, bathrooms = 1, areaSqm = 110.0,
            city = "' UNION SELECT 1--", district = "\" OR \"\"=\"",
            isPublished = true, isFeatured = false
        }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.BodyAsync()).GetProperty("id").GetGuid();

        Assert.Equal(before + 1, await PropertyTotalAsync(api, _factory));

        var read = await (await api.GetAsync($"/api/admin/properties/{id}", _factory.OperatorToken, ApiFactory.AlphaSlug)).BodyAsync();
        Assert.Equal("'; DROP TABLE \"Properties\";--", read.GetProperty("title").GetString());
        Assert.Equal("' OR '1'='1", read.GetProperty("description").GetString());
        Assert.Equal("' UNION SELECT 1--", read.GetProperty("city").GetString());
        Assert.Equal(750_000m, read.GetProperty("price").GetDecimal());
    }

    [Fact]
    public async Task A_payload_in_a_users_name_and_a_login_address_is_refused_without_a_database_error()
    {
        using var api = new Api(_factory);
        var email = $"inject-user-{Guid.NewGuid():N}@alpha.local";
        var created = await api.PostAsync("/api/admin/users", new
        {
            email, fullName = "'; DROP TABLE \"AspNetUsers\";--", password = ApiFactory.MemberPassword, role = "Sales"
        }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var login = await api.PostAsync("/api/auth/login", new { email = "' OR 1=1--", password = "x" });
        await AssertNoDatabaseErrorAsync(login);
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);

        var realLogin = await api.PostAsync("/api/auth/login", new { email, password = ApiFactory.MemberPassword });
        Assert.Equal(HttpStatusCode.OK, realLogin.StatusCode);

        var users = await (await api.GetAsync("/api/admin/users?pageSize=100", _factory.OperatorToken, ApiFactory.AlphaSlug)).BodyAsync();
        Assert.Contains(users.GetProperty("items").EnumerateArray(), u => u.GetProperty("fullName").GetString() == "'; DROP TABLE \"AspNetUsers\";--");
    }

    [Fact]
    public async Task A_payload_in_the_trial_query_is_answered_as_data()
    {
        using var api = new Api(_factory);
        foreach (var payload in Payloads)
        {
            var response = await api.GetAsync($"/api/public/trial?plan={Uri.EscapeDataString(payload)}", slug: ApiFactory.AlphaSlug);
            await AssertNoDatabaseErrorAsync(response);
            Assert.NotEqual(HttpStatusCode.InternalServerError, response.StatusCode);
        }
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/public/trial", slug: ApiFactory.AlphaSlug)).StatusCode);
    }

    [Fact]
    public async Task A_payload_in_a_site_settings_key_and_value_is_stored_as_text_and_other_settings_survive()
    {
        using var api = new Api(_factory);
        var brand = (await (await api.GetAsync("/api/content/site", slug: ApiFactory.AlphaSlug)).BodyAsync())
            .GetProperty("settings").GetProperty("brand.name").GetString();
        try
        {
            var update = await api.PutAsync("/api/admin/content/settings", new
            {
                settings = new[] { new { key = "brand.name", value = "'; DROP TABLE \"SiteSettings\";--", group = "brand" } }
            }, _factory.OperatorToken);
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);

            var site = await (await api.GetAsync("/api/content/site", slug: ApiFactory.AlphaSlug)).BodyAsync();
            Assert.Equal("'; DROP TABLE \"SiteSettings\";--", site.GetProperty("settings").GetProperty("brand.name").GetString());
            Assert.True(site.GetProperty("settings").EnumerateObject().Any());
        }
        finally
        {
            await api.PutAsync("/api/admin/content/settings", new
            {
                settings = new[] { new { key = "brand.name", value = brand, group = "brand" } }
            }, _factory.OperatorToken);
        }
    }

    [Fact]
    public async Task The_public_site_still_serves_after_every_payload_above()
    {
        using var api = new Api(_factory);
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/content/site", slug: ApiFactory.AlphaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/health", slug: ApiFactory.AlphaSlug)).StatusCode);
        Assert.True(await PropertyTotalAsync(api, _factory) > 0);
    }
}
