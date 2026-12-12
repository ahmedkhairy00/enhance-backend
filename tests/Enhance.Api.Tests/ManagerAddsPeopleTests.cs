using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Who a manager may put on the team. The workspace asked for one thing on Saturday: a manager hires brokers and
/// sales, never a manager and never an admin. That is a decision about the role being created, so it is tested on the
/// create route itself rather than through the menu that hides the option, because a menu is not a guard.
/// </summary>
[Collection(ApiCollection.Name)]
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
