using Enhance.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The stronger half of the schema gate. <see cref="SchemaCoverageTests"/> asks whether every column the model
/// declares exists - in a migration, or in the additive patches the app applies on start. This asks what EF itself
/// would apply: the model is compared against the last migration's snapshot, so a changed type, a renamed column, a
/// dropped index or a new constraint fails here even though the column names still line up.
///
/// <para>The only difference allowed is an added column that <see cref="SchemaPatches"/> declares, because that is
/// the one shape the startup patch can apply. Anything else means a deployment would run against a schema the app
/// does not expect - and on a SQL Server host that happens at startup, against real data.</para>
/// </summary>
public sealed class MigrationDriftTests
{
    [Fact]
    public void The_model_matches_the_last_migration_or_a_declared_patch()
    {
        using var context = new DesignTimeDbContextFactory().CreateDbContext(Array.Empty<string>());

        var snapshot = context.GetService<IMigrationsAssembly>().ModelSnapshot;
        Assert.NotNull(snapshot);

        var initializer = context.GetService<IModelRuntimeInitializer>();
        var snapshotModel = initializer.Initialize(snapshot!.Model, designTime: true, validationLogger: null);
        var currentModel = context.GetService<IDesignTimeModel>().Model;

        var differences = context.GetService<IMigrationsModelDiffer>()
            .GetDifferences(snapshotModel.GetRelationalModel(), currentModel.GetRelationalModel());

        var patched = SchemaPatches.AdditiveColumns
            .Select(c => $"{c.Table}.{c.Column}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var unhandled = new List<string>();
        foreach (var difference in differences)
        {
            // An added column is fine only when the startup patch adds it too. A column the patch knows about but
            // that is also in a migration is not a difference at all, so it never reaches this loop.
            if (difference is AddColumnOperation add && patched.Contains($"{add.Table}.{add.Name}"))
                continue;

            unhandled.Add(difference switch
            {
                AddColumnOperation added => $"+{added.Table}.{added.Name} (not declared in SchemaPatches)",
                DropColumnOperation drop => $"-{drop.Table}.{drop.Name}",
                AlterColumnOperation alter => $"~{alter.Table}.{alter.Name} (type or nullability changed)",
                RenameColumnOperation rename => $"{rename.Table}.{rename.Name} -> {rename.NewName}",
                _ => difference.GetType().Name
            });
        }

        Assert.True(unhandled.Count == 0,
            "EF would change the schema in ways the app cannot apply on start. Add a migration, or declare the added "
            + "column in SchemaPatches. The differences: " + string.Join("; ", unhandled.OrderBy(u => u, StringComparer.Ordinal)));
    }
}
