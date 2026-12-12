using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// People are rows, and this file makes them: a created account stays in the workspace for the rest of the run. It
/// gets its own factory and its own database so the tests that count people are not counting these.
/// </summary>
[CollectionDefinition(Name)]
public sealed class PeopleCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "people";
}

/// <summary>
/// Who a manager may put on the team. The workspace asked for one thing on Saturday: a manager hires brokers and
/// sales, never a manager and never an admin. That is a decision about the role being created, so it is tested on the
/// create route itself rather than through the menu that hides the option, because a menu is not a guard.
/// </summary>
[Collection(PeopleCollection.Name)]
public sealed class ManagerAddsPeopleTests
{
    private readonly ApiFactory _factory;

    public ManagerAddsPeopleTests(ApiFactory factory) => _factory = factory;

    private static object Person(string email, string role) => new
    {
        email,
        fullName = "New " + role,
        password = "Manager2026!x",
        role
    };

    [Fact]
    public async Task A_manager_adds_a_sales_account()
    {
        using var api = new Api(_factory);
        var response = await api.PostAsync("/api/admin/users", Person("manager-made-sales@alpha.local", "Sales"),
            _factory.ManagerToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Theory]
    [InlineData("Manager")]
    [InlineData("Admin")]
    public async Task A_manager_cannot_add_a_manager_or_an_admin(string role)
    {
        using var api = new Api(_factory);
        var response = await api.PostAsync("/api/admin/users", Person($"manager-made-{role.ToLowerInvariant()}@alpha.local", role),
            _factory.ManagerToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("A manager can add brokers and sales", body);
    }

    [Fact]
    public async Task An_admin_still_adds_a_manager()
    {
        using var api = new Api(_factory);
        var response = await api.PostAsync("/api/admin/users", Person("admin-made-manager@alpha.local", "Manager"),
            _factory.AlphaAdminToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }
}

/// <summary>
/// The other half of hiring: switching an account off. A manager may do it for a sales account on his own team and
/// for nothing else, which is the same boundary the calendar and the enquiry board already ask.
/// </summary>
[Collection(PeopleCollection.Name)]
public sealed class ManagerSwitchesPeopleOffTests
{
    private readonly ApiFactory _factory;

    public ManagerSwitchesPeopleOffTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task A_manager_switches_off_a_sales_colleague()
    {
        using var api = new Api(_factory);
        var created = await api.PostAsync("/api/admin/users",
            new { email = "switch-me@alpha.local", fullName = "Switch Me", password = "Manager2026!x", role = "Sales" },
            _factory.ManagerToken);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.BodyAsync()).GetProperty("id").GetGuid();

        var response = await api.PatchAsync($"/api/admin/users/{id}/active", new { isActive = false }, _factory.ManagerToken);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task A_manager_cannot_switch_off_a_manager()
    {
        using var api = new Api(_factory);
        var created = await api.PostAsync("/api/admin/users",
            new { email = "another-manager@alpha.local", fullName = "Another Manager", password = "Manager2026!x", role = "Manager" },
            _factory.AlphaAdminToken);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.BodyAsync()).GetProperty("id").GetGuid();

        var response = await api.PatchAsync($"/api/admin/users/{id}/active", new { isActive = false }, _factory.ManagerToken);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("Only an admin can switch off a manager or an admin", await response.Content.ReadAsStringAsync());
    }
}
