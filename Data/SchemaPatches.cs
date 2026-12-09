using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Data;

/// <summary>
/// Additive schema changes for databases that already exist. EF migrations are the plan of record, but the
/// tool is not available in this environment, so these run at startup: every statement is guarded by a
/// existence check, so running them twice changes nothing. When a migration is generated later it must
/// describe exactly these columns and tables.
/// </summary>
public static class SchemaPatches
{
    private static readonly (string Table, string Column, string SqliteType, string SqlServerType)[] Columns =
    {
        ("Projects", "ApprovalReference", "TEXT", "nvarchar(120)"),
        ("Projects", "ApprovalAuthority", "TEXT", "nvarchar(160)"),
        ("Projects", "ImageUrl", "TEXT", "nvarchar(600)"),
        ("Projects", "Latitude", "REAL", "float"),
        ("Projects", "Longitude", "REAL", "float"),
        ("Projects", "DeletedAt", "TEXT", "datetimeoffset"),
        ("Projects", "DeletedByUserId", "TEXT", "uniqueidentifier"),
        ("Projects", "DeletedReason", "TEXT", "nvarchar(300)"),
        ("Properties", "DeletedAt", "TEXT", "datetimeoffset"),
        ("Properties", "DeletedByUserId", "TEXT", "uniqueidentifier"),
        ("Properties", "DeletedReason", "TEXT", "nvarchar(300)"),
        ("Leads", "DeletedAt", "TEXT", "datetimeoffset"),
        ("Leads", "DeletedByUserId", "TEXT", "uniqueidentifier"),
        ("Leads", "DeletedReason", "TEXT", "nvarchar(300)"),
        ("AspNetUsers", "DeletedAt", "TEXT", "datetimeoffset"),
        ("AspNetUsers", "DeletedByUserId", "TEXT", "uniqueidentifier"),
        ("AspNetUsers", "DeletedReason", "TEXT", "nvarchar(300)"),
        ("ComponentPermissions", "UpdatedByUserId", "TEXT", "uniqueidentifier")
    };

    // Whole tables that a database created before them does not have. Both scripts are idempotent.
    private const string ViewingsSqlite = """
CREATE TABLE IF NOT EXISTS "Viewings" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_Viewings" PRIMARY KEY,
    "TenantId" TEXT NOT NULL,
    "PropertyId" TEXT NOT NULL,
    "LeadId" TEXT NULL,
    "Name" TEXT NOT NULL,
    "Email" TEXT NOT NULL,
    "Phone" TEXT NULL,
    "Notes" TEXT NULL,
    "StartsAt" TEXT NOT NULL,
    "DurationMinutes" INTEGER NOT NULL,
    "Status" TEXT NOT NULL,
    "OwnerId" TEXT NULL,
    "StatusReason" TEXT NULL,
    "CreatedAt" TEXT NOT NULL,
    "DecidedAt" TEXT NULL,
    CONSTRAINT "FK_Viewings_Properties_PropertyId" FOREIGN KEY ("PropertyId") REFERENCES "Properties" ("Id") ON DELETE CASCADE,
    CONSTRAINT "FK_Viewings_Leads_LeadId" FOREIGN KEY ("LeadId") REFERENCES "Leads" ("Id") ON DELETE SET NULL,
    CONSTRAINT "FK_Viewings_AspNetUsers_OwnerId" FOREIGN KEY ("OwnerId") REFERENCES "AspNetUsers" ("Id") ON DELETE SET NULL
);
CREATE INDEX IF NOT EXISTS "IX_Viewings_StartsAt" ON "Viewings" ("StartsAt");
CREATE INDEX IF NOT EXISTS "IX_Viewings_OwnerId_StartsAt" ON "Viewings" ("OwnerId", "StartsAt");
CREATE INDEX IF NOT EXISTS "IX_Viewings_PropertyId_StartsAt" ON "Viewings" ("PropertyId", "StartsAt");
""";

    private const string ViewingsSqlServer = """
IF OBJECT_ID(N'[Viewings]', N'U') IS NULL
BEGIN
    CREATE TABLE [Viewings] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_Viewings] PRIMARY KEY,
        [TenantId] uniqueidentifier NOT NULL,
        [PropertyId] uniqueidentifier NOT NULL,
        [LeadId] uniqueidentifier NULL,
        [Name] nvarchar(160) NOT NULL,
        [Email] nvarchar(320) NOT NULL,
        [Phone] nvarchar(40) NULL,
        [Notes] nvarchar(4000) NULL,
        [StartsAt] datetimeoffset NOT NULL,
        [DurationMinutes] int NOT NULL,
        [Status] nvarchar(16) NOT NULL,
        [OwnerId] uniqueidentifier NULL,
        [StatusReason] nvarchar(300) NULL,
        [CreatedAt] datetimeoffset NOT NULL,
        [DecidedAt] datetimeoffset NULL,
        CONSTRAINT [FK_Viewings_Properties_PropertyId] FOREIGN KEY ([PropertyId]) REFERENCES [Properties] ([Id]) ON DELETE CASCADE,
        CONSTRAINT [FK_Viewings_Leads_LeadId] FOREIGN KEY ([LeadId]) REFERENCES [Leads] ([Id]) ON DELETE SET NULL,
        CONSTRAINT [FK_Viewings_AspNetUsers_OwnerId] FOREIGN KEY ([OwnerId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE SET NULL
    );
    CREATE INDEX [IX_Viewings_StartsAt] ON [Viewings] ([StartsAt]);
    CREATE INDEX [IX_Viewings_OwnerId_StartsAt] ON [Viewings] ([OwnerId], [StartsAt]);
    CREATE INDEX [IX_Viewings_PropertyId_StartsAt] ON [Viewings] ([PropertyId], [StartsAt]);
END
""";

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

        if (sqlite)
        {
            await db.Database.ExecuteSqlRawAsync(ViewingsSqlite, ct);
        }
        else if (sqlServer)
        {
            await db.Database.ExecuteSqlRawAsync(ViewingsSqlServer, ct);
        }
    }
}
