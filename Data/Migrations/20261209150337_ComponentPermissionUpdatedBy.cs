using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Enhance.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ComponentPermissionUpdatedBy : Migration
    {
        /// <inheritdoc />
        // Snapshot-only. Both columns are added at startup by SchemaPatches (guarded, idempotent), because a
        // generated AddColumn would fail on every database that already has them: ComponentPermissions
        // .UpdatedByUserId here, and Projects.ImageUrl which was patched in earlier without a migration.
        // The model snapshot is what this migration records, so `has-pending-model-changes` stays clean.
        protected override void Up(MigrationBuilder migrationBuilder)
        {
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
