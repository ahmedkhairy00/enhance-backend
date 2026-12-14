using Enhance.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// A column the model has and the database does not is invisible to every behavioural test in this suite, because on
/// SQLite the schema is built from the model itself: it always has every column. Only the provider that runs migrations
/// can be missing one, and only in production. That is how MediaAssets.PosterUrl and PosterFileId shipped: they were
/// added to the entity with the media store, the migrations were never regenerated, and the additive patch list was
/// not extended, so every query that touched a media asset threw on the live host while the suite stayed green.
///
/// This closes that gap from the other side. It takes the model, subtracts what the migrations create, and insists
/// that everything left over is something SchemaPatches adds.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class SchemaCoverageTests
{
    private readonly ApiFactory _factory;

    public SchemaCoverageTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public void EveryColumnTheMigrationsDoNotCreateIsAddedByAPatch()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // Without the migration snapshot this test would pass by comparing the model with itself.
        var snapshot = db.GetService<IMigrationsAssembly>().ModelSnapshot;
        Assert.NotNull(snapshot);

        var migrated = Keys(snapshot!.Model);
        var model = ModelColumns(db.Model);
        var patched = SchemaPatches.AdditiveColumns
            .Select(c => $"{c.Table}.{c.Column}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var patchedTables = SchemaPatches.CreatedTables.ToHashSet(StringComparer.OrdinalIgnoreCase);

        var problems = new List<string>();
        foreach (var (table, columns) in model)
        {
            // A table no migration creates has to be one this file creates on purpose; anything else is a table that
            // would not exist on a database that predates it.
            if (!migrated.Any(k => k.StartsWith(table + ".", StringComparison.OrdinalIgnoreCase)))
            {
                if (!patchedTables.Contains(table))
                    problems.Add($"{table} (whole table: no migration creates it and SchemaPatches does not declare it)");
                continue;
            }

            foreach (var column in columns)
            {
                var key = $"{table}.{column}";
                if (!migrated.Contains(key) && !patched.Contains(key)) problems.Add(key);
            }
        }

        Assert.True(problems.Count == 0,
            "The model declares these, but no migration creates them and SchemaPatches does not add them, so a "
            + "database that predates them fails every query on their table: " + string.Join(", ", problems.OrderBy(p => p, StringComparer.Ordinal)));
    }

    private static HashSet<string> Keys(IModel model) =>
        ModelColumns(model).SelectMany(t => t.Value.Select(c => $"{t.Key}.{c}"))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, List<string>> ModelColumns(IModel model)
    {
        var tables = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var entity in model.GetEntityTypes())
        {
            var table = entity.GetTableName();
            if (string.IsNullOrEmpty(table)) continue;
            var storeObject = StoreObjectIdentifier.Table(table, entity.GetSchema());
            if (!tables.TryGetValue(table, out var columns)) tables[table] = columns = new List<string>();
            foreach (var property in entity.GetProperties())
            {
                var column = property.GetColumnName(storeObject);
                if (!string.IsNullOrEmpty(column)) columns.Add(column);
            }
        }
        return tables;
    }
}
