using System.Text.Json;
using Enhance.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The four demo workspaces hold sixteen accounts whose passwords are written in this public repository. The switch
/// that creates them must therefore be off unless someone asks for it by name, and a host that sets nothing must not
/// end up with them. These tests hold both halves of that: the shipped configuration, and a running application.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class DemoSeedTests
{
    private readonly ApiFactory _factory;

    public DemoSeedTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public void The_shipped_configuration_does_not_ask_for_the_demo_workspaces()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        Assert.True(File.Exists(path), $"appsettings.json was not copied next to the tests: {path}");

        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var seed = document.RootElement.GetProperty("Seed");
        Assert.True(seed.TryGetProperty("DemoTenants", out var flag),
            "Seed:DemoTenants must be stated in the shipped configuration, not left to a reader to guess.");
        Assert.False(flag.GetBoolean(),
            "Seed:DemoTenants is on in the shipped appsettings.json, so a deployment that sets nothing creates sixteen accounts whose passwords are in the repository.");
    }

    [Fact]
    public async Task A_host_that_does_not_ask_has_no_demo_workspaces()
    {
        // The suite starts the application the way a deployment does, setting only Seed__Enabled. Nothing here names
        // the demo switch, so none of the four may exist.
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var demo = await db.Tenants.AsNoTracking()
            .Where(t => t.Slug.StartsWith(DemoTenantSeed.SlugPrefix))
            .Select(t => t.Slug)
            .ToListAsync();

        Assert.True(demo.Count == 0,
            "These demo workspaces were created without anyone asking for them: " + string.Join(", ", demo));
    }
}
