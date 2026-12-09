using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Enhance.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class TenantScopedUniqueIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Translations_LanguageCode_Namespace_EntityKey_Field",
                table: "Translations");

            migrationBuilder.DropIndex(
                name: "IX_SiteSettings_Key",
                table: "SiteSettings");

            migrationBuilder.DropIndex(
                name: "IX_SitePages_Slug",
                table: "SitePages");

            migrationBuilder.DropIndex(
                name: "IX_Properties_Slug",
                table: "Properties");

            migrationBuilder.DropIndex(
                name: "IX_Projects_Slug",
                table: "Projects");

            migrationBuilder.DropIndex(
                name: "IX_EmailSuppressions_Email",
                table: "EmailSuppressions");

            migrationBuilder.CreateIndex(
                name: "IX_Translations_LanguageCode",
                table: "Translations",
                column: "LanguageCode");

            migrationBuilder.CreateIndex(
                name: "IX_Translations_TenantId_LanguageCode_Namespace_EntityKey_Field",
                table: "Translations",
                columns: new[] { "TenantId", "LanguageCode", "Namespace", "EntityKey", "Field" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SiteSettings_TenantId_Key",
                table: "SiteSettings",
                columns: new[] { "TenantId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SitePages_TenantId_Slug",
                table: "SitePages",
                columns: new[] { "TenantId", "Slug" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Properties_TenantId_Slug",
                table: "Properties",
                columns: new[] { "TenantId", "Slug" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Projects_TenantId_Slug",
                table: "Projects",
                columns: new[] { "TenantId", "Slug" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EmailSuppressions_TenantId_Email",
                table: "EmailSuppressions",
                columns: new[] { "TenantId", "Email" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Translations_LanguageCode",
                table: "Translations");

            migrationBuilder.DropIndex(
                name: "IX_Translations_TenantId_LanguageCode_Namespace_EntityKey_Field",
                table: "Translations");

            migrationBuilder.DropIndex(
                name: "IX_SiteSettings_TenantId_Key",
                table: "SiteSettings");

            migrationBuilder.DropIndex(
                name: "IX_SitePages_TenantId_Slug",
                table: "SitePages");

            migrationBuilder.DropIndex(
                name: "IX_Properties_TenantId_Slug",
                table: "Properties");

            migrationBuilder.DropIndex(
                name: "IX_Projects_TenantId_Slug",
                table: "Projects");

            migrationBuilder.DropIndex(
                name: "IX_EmailSuppressions_TenantId_Email",
                table: "EmailSuppressions");

            migrationBuilder.CreateIndex(
                name: "IX_Translations_LanguageCode_Namespace_EntityKey_Field",
                table: "Translations",
                columns: new[] { "LanguageCode", "Namespace", "EntityKey", "Field" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SiteSettings_Key",
                table: "SiteSettings",
                column: "Key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SitePages_Slug",
                table: "SitePages",
                column: "Slug",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Properties_Slug",
                table: "Properties",
                column: "Slug",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Projects_Slug",
                table: "Projects",
                column: "Slug",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EmailSuppressions_Email",
                table: "EmailSuppressions",
                column: "Email",
                unique: true);
        }
    }
}
