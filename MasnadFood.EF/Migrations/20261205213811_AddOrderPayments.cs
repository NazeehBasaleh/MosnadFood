using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MasnadFood.EF.Migrations
{
    /// <inheritdoc />
    public partial class AddOrderPayments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OrderPayments",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    OperationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderId = table.Column<int>(type: "int", nullable: false),
                    OrderRevision = table.Column<int>(type: "int", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    TransactionType = table.Column<int>(type: "int", nullable: false),
                    ReversedPaymentId = table.Column<int>(type: "int", nullable: true),
                    PerformedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OccurredAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Note = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderPayments", x => x.Id);
                    table.CheckConstraint("CK_OrderPayments_Amount_Positive", "[Amount] > 0");
                    table.CheckConstraint("CK_OrderPayments_OperationId_NotEmpty", "[OperationId] <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("CK_OrderPayments_OrderRevision_Positive", "[OrderRevision] >= 1");
                    table.CheckConstraint("CK_OrderPayments_ReversalReason_Required", "[TransactionType] = 1 OR ([Note] IS NOT NULL AND LEN(LTRIM(RTRIM(REPLACE(REPLACE(REPLACE(REPLACE([Note], NCHAR(9), N''), NCHAR(10), N''), NCHAR(13), N''), NCHAR(160), N'')))) > 0)");
                    table.CheckConstraint("CK_OrderPayments_SelfReference_NotEqual", "[ReversedPaymentId] IS NULL OR [ReversedPaymentId] <> [Id]");
                    table.CheckConstraint("CK_OrderPayments_TransactionType_ReversedPayment", "([TransactionType] = 1 AND [ReversedPaymentId] IS NULL) OR ([TransactionType] = 2 AND [ReversedPaymentId] IS NOT NULL)");
                    table.CheckConstraint("CK_OrderPayments_TransactionType_Valid", "[TransactionType] IN (1, 2)");
                    table.ForeignKey(
                        name: "FK_OrderPayments_AspNetUsers_PerformedByUserId",
                        column: x => x.PerformedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderPayments_OrderPayments_ReversedPaymentId",
                        column: x => x.ReversedPaymentId,
                        principalTable: "OrderPayments",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_OrderPayments_Orders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "Orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_OrderPayments_OrderId_OrderRevision_OccurredAtUtc",
                table: "OrderPayments",
                columns: new[] { "OrderId", "OrderRevision", "OccurredAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_OrderPayments_PerformedByUserId_OccurredAtUtc",
                table: "OrderPayments",
                columns: new[] { "PerformedByUserId", "OccurredAtUtc" });

            migrationBuilder.CreateIndex(
                name: "UX_OrderPayments_OperationId",
                table: "OrderPayments",
                column: "OperationId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_OrderPayments_ReversedPaymentId",
                table: "OrderPayments",
                column: "ReversedPaymentId",
                unique: true,
                filter: "[ReversedPaymentId] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OrderPayments");
        }
    }
}
