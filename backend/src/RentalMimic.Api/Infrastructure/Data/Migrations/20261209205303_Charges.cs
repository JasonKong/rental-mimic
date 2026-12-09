using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RentalMimic.Api.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class Charges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_OrderEvents_Type",
                table: "OrderEvents");

            migrationBuilder.CreateTable(
                name: "OrderCharges",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    OrderId = table.Column<int>(type: "int", nullable: false),
                    Type = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    AssetId = table.Column<int>(type: "int", nullable: true),
                    Net = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    TaxRate = table.Column<decimal>(type: "decimal(5,4)", precision: 5, scale: 4, nullable: false),
                    Tax = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    Total = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<int>(type: "int", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedBy = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderCharges", x => x.Id);
                    table.CheckConstraint("CK_OrderCharges_Amounts", "[Net] > 0 AND [Net] <= 100000 AND [TaxRate] >= 0 AND [Tax] >= 0 AND [Total] = [Net] + [Tax]");
                    table.CheckConstraint("CK_OrderCharges_Type", "[Type] IN ('Damage', 'Cleaning', 'Other')");
                    table.ForeignKey(
                        name: "FK_OrderCharges_Assets_AssetId",
                        column: x => x.AssetId,
                        principalTable: "Assets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderCharges_Orders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "Orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_OrderEvents_Type",
                table: "OrderEvents",
                sql: "[Type] IN ('Created', 'Edited', 'Confirmed', 'CheckedOut', 'CheckedIn', 'Closed', 'Cancelled', 'DepositPaid', 'DepositRefunded', 'ChargeAdded', 'ChargeRemoved', 'PaymentTaken', 'RefundGiven', 'WrittenOff')");

            migrationBuilder.CreateIndex(
                name: "IX_OrderCharges_AssetId",
                table: "OrderCharges",
                column: "AssetId");

            migrationBuilder.CreateIndex(
                name: "IX_OrderCharges_OrderId",
                table: "OrderCharges",
                column: "OrderId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OrderCharges");

            migrationBuilder.DropCheckConstraint(
                name: "CK_OrderEvents_Type",
                table: "OrderEvents");

            migrationBuilder.AddCheckConstraint(
                name: "CK_OrderEvents_Type",
                table: "OrderEvents",
                sql: "[Type] IN ('Created', 'Edited', 'Confirmed', 'CheckedOut', 'CheckedIn', 'Closed', 'Cancelled', 'DepositPaid', 'DepositRefunded')");
        }
    }
}
