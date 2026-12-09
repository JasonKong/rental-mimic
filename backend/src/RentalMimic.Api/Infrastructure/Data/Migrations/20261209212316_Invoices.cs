using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RentalMimic.Api.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class Invoices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "InvoiceCounters",
                columns: table => new
                {
                    RegionId = table.Column<int>(type: "int", nullable: false),
                    Last = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceCounters", x => x.RegionId);
                    table.CheckConstraint("CK_InvoiceCounters_Last", "[Last] >= 1");
                    table.ForeignKey(
                        name: "FK_InvoiceCounters_Regions_RegionId",
                        column: x => x.RegionId,
                        principalTable: "Regions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Invoices",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    OrderId = table.Column<int>(type: "int", nullable: false),
                    Number = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    IssuedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Currency = table.Column<string>(type: "varchar(3)", unicode: false, maxLength: 3, nullable: false),
                    TaxRate = table.Column<decimal>(type: "decimal(5,4)", precision: 5, scale: 4, nullable: false),
                    OrderNumber = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    CustomerCode = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    CustomerName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    BranchCode = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    BranchName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Lines = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ChargeLines = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Gross = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    Discount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    Subtotal = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    HireTax = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    ChargesNet = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    ChargesTax = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    Total = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    DepositApplied = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    PaidAtBranch = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    RefundedAtBranch = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    WrittenOff = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    WriteOffReason = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Invoices", x => x.Id);
                    table.CheckConstraint("CK_Invoices_Amounts", "[Gross] >= 0 AND [Discount] >= 0 AND [Discount] <= [Gross] AND [Subtotal] = [Gross] - [Discount] AND [HireTax] >= 0 AND [ChargesNet] >= 0 AND [ChargesTax] >= 0 AND [Total] = [Subtotal] + [HireTax] + [ChargesNet] + [ChargesTax]");
                    table.CheckConstraint("CK_Invoices_Json", "ISJSON([Lines]) = 1 AND ISJSON([ChargeLines]) = 1");
                    table.CheckConstraint("CK_Invoices_Settled", "[DepositApplied] >= 0 AND [PaidAtBranch] >= 0 AND [RefundedAtBranch] >= 0 AND [WrittenOff] >= 0 AND [Total] - [DepositApplied] - [PaidAtBranch] + [RefundedAtBranch] - [WrittenOff] = 0 AND (([WrittenOff] > 0 AND [WriteOffReason] IS NOT NULL) OR ([WrittenOff] = 0 AND [WriteOffReason] IS NULL))");
                    table.ForeignKey(
                        name: "FK_Invoices_Orders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "Orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_Number",
                table: "Invoices",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_OrderId",
                table: "Invoices",
                column: "OrderId",
                unique: true);

            // Insert-only: every update and delete fails with an error, whoever runs it. Resets
            // switch the trigger off around their own delete.
            migrationBuilder.Sql("""
                CREATE TRIGGER [Invoices_InsertOnly] ON [Invoices]
                INSTEAD OF UPDATE, DELETE
                AS
                BEGIN
                    THROW 51002, 'Invoices are insert-only; they cannot be changed or removed.', 1;
                END
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "InvoiceCounters");

            migrationBuilder.DropTable(
                name: "Invoices");
        }
    }
}
