using System.Net;
using System.Text.Json;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The report set is the whole team's numbers, so a broker is refused it while keeping their own book, and the
/// privileges screen tells a broker the same thing the API enforces: a component reads visible only where the routes
/// behind it would actually let that role in.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ReportsAccessTests
{
    private readonly ApiFactory _factory;

    public ReportsAccessTests(ApiFactory factory) => _factory = factory;

    private static bool Visible(JsonElement permissions, string key) =>
        permissions.GetProperty("components").EnumerateArray()
            .First(component => component.GetProperty("key").GetString() == key)
            .GetProperty("visible").GetBoolean();

    [Fact]
    public async Task A_broker_is_refused_the_team_reports_and_keeps_their_own_work()
    {
        using var api = new Api(_factory);

        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.GetAsync("/api/admin/reports", _factory.SalesToken, ApiFactory.AlphaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.GetAsync("/api/admin/reports/schedule", _factory.SalesToken, ApiFactory.AlphaSlug)).StatusCode);

        // A broker's own book is untouched by this: the leads and the calendar are still theirs to work.
        Assert.Equal(HttpStatusCode.OK,
            (await api.GetAsync("/api/admin/leads", _factory.SalesToken, ApiFactory.AlphaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await api.GetAsync("/api/admin/viewings", _factory.SalesToken, ApiFactory.AlphaSlug)).StatusCode);

        // A Manager reads the reports; the schedule email stays the Admin's.
        Assert.Equal(HttpStatusCode.OK,
            (await api.GetAsync("/api/admin/reports", _factory.ManagerToken, ApiFactory.AlphaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.GetAsync("/api/admin/reports/schedule", _factory.ManagerToken, ApiFactory.AlphaSlug)).StatusCode);

        Assert.Equal(HttpStatusCode.OK,
            (await api.GetAsync("/api/admin/reports", _factory.OperatorToken, ApiFactory.AlphaSlug)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await api.GetAsync("/api/admin/reports/schedule", _factory.OperatorToken, ApiFactory.AlphaSlug)).StatusCode);
    }

    [Fact]
    public async Task The_privileges_screen_tells_a_broker_the_truth_about_the_five()
    {
        using var api = new Api(_factory);
        var sales = await (await api.GetAsync("/api/permissions/me", _factory.SalesToken, ApiFactory.AlphaSlug)).BodyAsync();

        foreach (var key in new[]
                 {
                     "admin.users", "admin.permissions", "admin.reports", "admin.reports.scheduled",
                     // The library is the site's content, and the site belongs to the people who edit it.
                     "admin.media"
                 })
            Assert.False(Visible(sales, key), $"{key} reads visible for a broker, whose routes refuse them");

        // The components a broker does hold stay visible, so this is a correction and not a blanket switch-off.
        // Their own report is one of them: the team's set and their own book are two permissions, not one.
        // A broker composes campaigns now, to his own book and his own VIPs: the component is his, the audience is not.
        foreach (var key in new[] { "admin.overview", "admin.contracts", "admin.reports.mine", "admin.campaigns" })
            Assert.True(Visible(sales, key), $"{key} reads hidden for a broker, whose routes let them in");

        var manager = await (await api.GetAsync("/api/permissions/me", _factory.ManagerToken, ApiFactory.AlphaSlug)).BodyAsync();
        foreach (var key in new[]
                 {
                     "admin.campaigns", "admin.reports", "admin.reports.scheduled", "admin.properties", "admin.reports.mine",
                     "admin.media"
                 })
            Assert.True(Visible(manager, key), $"{key} reads hidden for a Manager, whose routes let them in");
        foreach (var key in new[] { "admin.users", "admin.permissions" })
            Assert.False(Visible(manager, key), $"{key} reads visible for a Manager, whose routes refuse them");
    }

    /// <summary>
    /// The general form of the same drift, in both directions and for the role it was reported against: every admin
    /// route the answer says a broker may reach must not answer 403, and every one it says they may not must. Only
    /// the routes that need no id are called, because the rest would be testing the id rather than the role.
    /// </summary>
    [Fact]
    public async Task What_the_screen_says_a_broker_may_reach_is_what_the_api_allows()
    {
        using var api = new Api(_factory);
        var me = await (await api.GetAsync("/api/permissions/me", _factory.SalesToken, ApiFactory.AlphaSlug)).BodyAsync();

        var routes = me.GetProperty("routes").EnumerateArray()
            .Where(route => route.GetProperty("method").GetString() == "GET")
            .Where(route => route.GetProperty("path").GetString()!.StartsWith("/api/admin", StringComparison.OrdinalIgnoreCase))
            .Where(route => !route.GetProperty("path").GetString()!.Contains('{'))
            .ToList();
        Assert.NotEmpty(routes);

        foreach (var route in routes)
        {
            var path = route.GetProperty("path").GetString()!;
            var allowed = route.GetProperty("allowed").GetBoolean();
            var response = await api.GetAsync(path, _factory.SalesToken, ApiFactory.AlphaSlug);
            if (allowed)
                Assert.True(response.StatusCode != HttpStatusCode.Forbidden,
                    $"the screen says a broker may reach {path}, but the API refused it");
            else
                Assert.True(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound,
                    $"the screen says a broker is refused {path}, but the API answered {(int)response.StatusCode}");
        }
    }

    [Fact]
    public async Task The_catalogue_holds_no_switch_that_cannot_change_anything()
    {
        using var api = new Api(_factory);
        var catalogue = await (await api.GetAsync("/api/admin/permissions/catalogue", _factory.OperatorToken)).BodyAsync();

        // The plan screen's only route is the snapshot the front reads for every staff role, so a switch over it would
        // change nothing. It was in the catalogue and was removed rather than left reading as a permission.
        Assert.DoesNotContain("admin.billing", catalogue.GetRawText());
    }
}
