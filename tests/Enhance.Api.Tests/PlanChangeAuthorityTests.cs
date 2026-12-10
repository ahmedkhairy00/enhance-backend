using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// A workspace reads its own subscription and cannot move itself onto another plan. The switch is the platform
/// console's, behind the same grant that governs the workspace list, because the pilot is billed by hand and
/// nothing behind that switch takes a payment.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class PlanChangeAuthorityTests
{
    private readonly ApiFactory _factory;

    public PlanChangeAuthorityTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task A_workspace_admin_reads_the_plan_and_cannot_change_it()
    {
        using var api = new Api(_factory);
        // A plain workspace Admin: the owner account carries the platform grant, so it is the wrong person to ask.
        var admin = _factory.BetaAdminToken;

        var read = await api.GetAsync("/api/billing/subscription", admin, ApiFactory.BetaSlug);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);

        // The old workspace-side switch is gone, not merely refused: nothing answers there any more.
        var oldRoute = await api.PutAsync("/api/admin/billing/subscription",
            new { planCode = "scale", status = "Active" }, admin, ApiFactory.BetaSlug);
        Assert.Equal(HttpStatusCode.NotFound, oldRoute.StatusCode);

        // The console switch exists and refuses this Admin, who holds no platform grant.
        var consoleRoute = await api.PutAsync($"/api/platform/workspaces/{_factory.BetaTenantId}/subscription",
            new { planCode = "scale", status = "Active" }, admin, ApiFactory.BetaSlug);
        Assert.Equal(HttpStatusCode.Forbidden, consoleRoute.StatusCode);

        var stillOwnPlan = await api.GetAsync("/api/billing/subscription", admin, ApiFactory.BetaSlug);
        Assert.Equal(HttpStatusCode.OK, stillOwnPlan.StatusCode);
        Assert.NotEqual("scale", (await stillOwnPlan.BodyAsync()).GetProperty("planCode").GetString());
    }

    [Fact]
    public async Task The_console_moves_a_workspace_plan_and_the_workspace_reads_it_back()
    {
        using var api = new Api(_factory);

        var before = await api.GetAsync("/api/billing/subscription", _factory.BetaAdminToken, ApiFactory.BetaSlug);
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        var beforeBody = await before.BodyAsync();
        var beforePlan = beforeBody.GetProperty("planCode").GetString();
        var beforeStatus = beforeBody.GetProperty("status").GetString();
        Assert.NotEqual("scale", beforePlan);

        try
        {
            var change = await api.PutAsync($"/api/platform/workspaces/{_factory.BetaTenantId}/subscription",
                new { planCode = "scale", status = "Active" }, _factory.OperatorToken, ApiFactory.AlphaSlug);
            Assert.True(change.IsSuccessStatusCode, await change.TextAsync());

            var after = await api.GetAsync("/api/billing/subscription", _factory.BetaAdminToken, ApiFactory.BetaSlug);
            Assert.Equal(HttpStatusCode.OK, after.StatusCode);
            var afterBody = await after.BodyAsync();
            Assert.Equal("scale", afterBody.GetProperty("planCode").GetString());
            Assert.Equal("Active", afterBody.GetProperty("status").GetString());

            // The console's own list agrees with what the workspace reads.
            var listed = await api.GetAsync($"/api/platform/workspaces?search={ApiFactory.BetaSlug}",
                _factory.OperatorToken, ApiFactory.AlphaSlug);
            Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
            var rows = (await listed.BodyAsync()).GetProperty("items");
            var row = rows.EnumerateArray().First(r => r.GetProperty("slug").GetString() == ApiFactory.BetaSlug);
            Assert.Equal("scale", row.GetProperty("planCode").GetString());
        }
        finally
        {
            var restore = await api.PutAsync($"/api/platform/workspaces/{_factory.BetaTenantId}/subscription",
                new { planCode = beforePlan, status = beforeStatus }, _factory.OperatorToken, ApiFactory.AlphaSlug);
            Assert.True(restore.IsSuccessStatusCode, await restore.TextAsync());
        }
    }
}
