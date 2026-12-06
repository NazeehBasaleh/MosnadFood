using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MasnadFood.EF.Migrations
{
    /// <inheritdoc />
    public partial class AllowZeroOrderSessionCompletion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_DailySessions_ExportedStatusMetadata",
                table: "DailySessions");

            migrationBuilder.AddCheckConstraint(
                name: "CK_DailySessions_ExportedStatusMetadata",
                table: "DailySessions",
                sql: "[Status] NOT IN (4, 5) OR ([Status] = 4 AND [ExportedAtUtc] IS NOT NULL AND [ExportedByUserId] IS NOT NULL) OR ([Status] = 5 AND (([ExportedAtUtc] IS NOT NULL AND [ExportedByUserId] IS NOT NULL) OR ([ExportedAtUtc] IS NULL AND [ExportedByUserId] IS NULL AND [DeliveryFee] IS NOT NULL AND [DeliveryFee] = 0)))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_DailySessions_ExportedStatusMetadata",
                table: "DailySessions");

            migrationBuilder.AddCheckConstraint(
                name: "CK_DailySessions_ExportedStatusMetadata",
                table: "DailySessions",
                sql: "[Status] NOT IN (4, 5) OR ([ExportedAtUtc] IS NOT NULL AND [ExportedByUserId] IS NOT NULL)");
        }
    }
}
