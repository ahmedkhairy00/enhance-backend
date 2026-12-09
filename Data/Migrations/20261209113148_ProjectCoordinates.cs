using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Enhance.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ProjectCoordinates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Deliberately empty. Projects.Latitude and Projects.Longitude are added by SchemaPatches on every start,
            // on old and new databases alike, so adding them here would fail on any database that already has them
            // with a duplicate column error, and a failure here runs before the API listens. This migration exists
            // only to bring the model snapshot in line with the entity, which is what keeps EF from refusing to
            // migrate at all.
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Empty for the same reason as Up: the columns belong to SchemaPatches, which never drops them.
        }
    }
}
