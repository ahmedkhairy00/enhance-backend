using System.Net;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Every endpoint takes a CancellationToken, and the token actually stops the work.
///
/// The parameter on its own does nothing: it is threaded from the endpoint through the service into the EF call, and
/// that is what makes a closed browser stop a query instead of leaving it running to SQL Server. The surface already
/// works this way - 477 EF calls in Features/ pass the token and none omit it - so these two tests exist to keep it
/// that way: one fails when an endpoint is added without the parameter, the other proves a cancelled token stops a
/// query rather than returning rows.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class CancellationTokenCoverageTests
{
    private readonly ApiFactory _factory;

    public CancellationTokenCoverageTests(ApiFactory factory) => _factory = factory;

    /// <summary>
    /// The source, not the endpoint metadata: a minimal API handler is a delegate, and the endpoint does not carry its
    /// parameter types. Reading the files is the cheapest way to make a missing token fail the suite by name.
    /// </summary>
    [Fact]
    public void Every_endpoint_declares_a_cancellation_token()
    {
        var features = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Features"));
        Assert.True(Directory.Exists(features), $"Features/ was not found at {features}");

        var missing = new List<string>();
        var endpoints = 0;

        foreach (var file in Directory.EnumerateFiles(features, "*.cs", SearchOption.AllDirectories))
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                if (!System.Text.RegularExpressions.Regex.IsMatch(lines[i], @"\.Map(Get|Post|Put|Patch|Delete)\(")) continue;
                endpoints++;
                var window = string.Join('\n', lines.Skip(i).Take(12));
                var signature = window.Split("=>")[0];
                if (!signature.Contains("CancellationToken", StringComparison.Ordinal))
                    missing.Add($"{Path.GetFileName(file)}:{i + 1}");
            }
        }

        Assert.True(endpoints > 100, $"The walk found only {endpoints} endpoints, so it is not reading the source it thinks it is.");
        Assert.True(missing.Count == 0,
            "These endpoints do not take a CancellationToken: " + string.Join(", ", missing));
    }

    [Fact]
    public async Task A_cancelled_token_stops_a_query_and_a_write()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        // A query answers nothing rather than answering rows: the caller who went away is not owed a result.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => db.Properties.CountAsync(cancelled.Token));

        // And a write that was in flight is not applied.
        db.Properties.Add(new Property
        {
            Title = "A write nobody waited for",
            Slug = $"cancelled-{Guid.NewGuid():N}",
            City = "Cairo",
            District = "Maadi"
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => db.SaveChangesAsync(cancelled.Token));
    }
}
