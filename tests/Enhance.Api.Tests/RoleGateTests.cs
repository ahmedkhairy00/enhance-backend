using System.Net;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Who may open the console's writing screens, and the one person a permission can never shut out.
///
/// A broker's sidebar was showing Translations, Page text, Media, Plan and Reports because the API said the routes
/// were allowed. Hiding them in the sidebar would have been hiding screens the server still served, so the policy
/// moved instead: those screens are a manager's or an admin's. And the workspace's own owner sees their own figures
/// whatever rows exist, because a component permission is a grant the owner gives other people, not a switch that can
/// lock the owner out of the workspace they pay for.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class RoleGateTests
{
    private readonly ApiFactory _factory;

    public RoleGateTests(ApiFactory factory) => _factory = factory;

    [Theory]
    [InlineData("/api/admin/content/hero")]
    [InlineData("/api/admin/media")]
    [InlineData("/api/billing/subscription")]
    public async Task A_broker_is_refused_the_screens_that_are_a_manager_s(string path)
    {
        using var api = new Api(_factory);

        var refused = await api.GetAsync(path, _factory.SalesToken, ApiFactory.AlphaSlug);

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }

    [Fact]
    public async Task The_workspace_owner_still_reads_their_figures_with_a_stored_row_that_hides_them()
    {
        using var api = new Api(_factory);

        // The shape that produced the screenshot: a stored role row that hides the reports component from Admin.
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var row = await db.ComponentPermissions.IgnoreQueryFilters()
                .FirstOrDefaultAsync(p => p.RoleName == "Admin" && p.ComponentKey == "admin.reports");
            if (row is null)
            {
                db.ComponentPermissions.Add(new ComponentPermission
                {
                    RoleName = "Admin",
                    ComponentKey = "admin.reports",
                    IsVisible = false
                });
            }
            else
            {
                row.IsVisible = false;
            }

            await db.SaveChangesAsync();
        }

        var reports = await api.GetAsync("/api/admin/reports", _factory.OperatorToken, ApiFactory.AlphaSlug);

        Assert.Equal(HttpStatusCode.OK, reports.StatusCode);
    }
}
