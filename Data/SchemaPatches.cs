using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Data;

/// <summary>
/// Additive schema changes for databases that already exist. EF migrations are the plan of record, but the
/// tool is not available in this environment, so these run at startup: every statement is guarded by a
/// existence check, so running them twice changes nothing. When a migration is generated later it must
/// describe exactly these columns.
/// </summary>
public static class SchemaPatches
{
    private static readonly (string Table, string Column, string SqliteType, string SqlServerType)[] Columns =
    {
        ("Projects", "ApprovalReference", "TEXT", "nvarchar(120)"),
        ("Projects", "ApprovalAuthority", "TEXT", "nvarchar(160)")
    };

    public static async Task ApplyAsync(AppDbContext db, ILogger logger, CancellationToken ct = default)
    {
        var sqlite = db.Database.IsSqlite();
        var sqlServer = db.Database.IsSqlServer();
        if (!sqlite && !sqlServer) return;

#pragma warning disable EF1002 // table and column names are compile-time constants from the list above, never user input
        foreach (var (table, column, sqliteType, sqlServerType) in Columns)
        {
            var exists = sqlite
                ? await db.Database
                    .SqlQueryRaw<int>($"SELECT COUNT(*) AS Value FROM pragma_table_info('{table}') WHERE name = '{column}'")
                    .SingleAsync(ct) > 0
                : await db.Database
                    .SqlQueryRaw<int>($"SELECT COUNT(*) AS Value FROM sys.columns WHERE object_id = OBJECT_ID('{table}') AND name = '{column}'")
                    .SingleAsync(ct) > 0;

            if (exists) continue;

            var ddl = sqlite
                ? $"ALTER TABLE \"{table}\" ADD COLUMN \"{column}\" {sqliteType} NULL"
                : $"ALTER TABLE [{table}] ADD [{column}] {sqlServerType} NULL";

            await db.Database.ExecuteSqlRawAsync(ddl, ct);
            logger.LogInformation("Schema patch applied: {Table}.{Column}", table, column);
        }
#pragma warning restore EF1002
    }
}
