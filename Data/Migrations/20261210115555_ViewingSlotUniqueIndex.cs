using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Enhance.Api.Data.Migrations
{
    /// <summary>
    /// One advisor, one slot. The booking endpoint's check before the write gives the public form a good message
    /// when it wins the race; this index is what holds when two bookings arrive together.
    ///
    /// Only the index is created here, not the rest of what the model carries beyond the previous migration. Those
    /// columns and tables are created by <see cref="Data.SchemaPatches"/> at startup, because a database that already
    /// has them through a patch would fail this migration if it tried to add them a second time.
    /// </summary>
    public partial class ViewingSlotUniqueIndex : Migration
    {
        private const string DuplicateReason =
            "Duplicate slot: another booking already held this advisor at this time";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // A database that booked two people into one advisor's slot before this index existed would fail the
            // index. Keep the earliest booking and cancel the rest: a real enquiry is not deleted, and the slot the
            // customer was promised still holds.
            migrationBuilder.Sql("""
                ;WITH ranked AS (
                    SELECT [Id],
                           ROW_NUMBER() OVER (PARTITION BY [TenantId], [OwnerId], [StartsAt]
                                              ORDER BY [CreatedAt], [Id]) AS [Row]
                    FROM [Viewings]
                    WHERE [OwnerId] IS NOT NULL AND [Status] <> 'Cancelled'
                )
                UPDATE [Viewings]
                   SET [Status] = 'Cancelled',
                       [StatusReason] = 'Duplicate slot: another booking already held this advisor at this time'
                 WHERE [Id] IN (SELECT [Id] FROM ranked WHERE [Row] > 1);
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Viewings_Owner_Slot",
                table: "Viewings",
                columns: new[] { "TenantId", "OwnerId", "StartsAt" },
                unique: true,
                filter: "[OwnerId] IS NOT NULL AND [Status] <> 'Cancelled'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Viewings_Owner_Slot",
                table: "Viewings");
        }
    }
}
