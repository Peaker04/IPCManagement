using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IPCManagement.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddMenuAmendmentOriginMode : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "originMode",
                table: "menuamendments",
                type: "varchar(40)",
                maxLength: 40,
                nullable: false,
                defaultValue: "DEFAULT",
                collation: "utf8mb4_unicode_ci")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "ixMenuAmendmentsOriginModeStatus",
                table: "menuamendments",
                columns: new[] { "originMode", "status" });

            migrationBuilder.Sql(
                """
                UPDATE menuamendments
                SET originMode = 'MATERIAL_RECONCILIATION'
                WHERE (baseMenuVersionId IS NOT NULL AND impactSnapshotJson LIKE '%"MaterialImpact":[%')
                   OR menuAmendmentId IN (SELECT DISTINCT menuAmendmentId FROM reconciliationsourcerevisions WHERE menuAmendmentId IS NOT NULL);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ixMenuAmendmentsOriginModeStatus",
                table: "menuamendments");

            migrationBuilder.DropColumn(
                name: "originMode",
                table: "menuamendments");
        }
    }
}
