using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RentalMimic.Api.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class DebitNotes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_OrderEvents_Type",
                table: "OrderEvents");

            migrationBuilder.CreateTable(
                name: "DebitNoteCounters",
                columns: table => new
                {
                    RegionId = table.Column<int>(type: "int", nullable: false),
                    Last = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DebitNoteCounters", x => x.RegionId);
                    table.CheckConstraint("CK_DebitNoteCounters_Last", "[Last] >= 1");
                    table.ForeignKey(
                        name: "FK_DebitNoteCounters_Regions_RegionId",
                        column: x => x.RegionId,
                        principalTable: "Regions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DebitNotes",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    InvoiceId = table.Column<int>(type: "int", nullable: false),
                    OrderId = table.Column<int>(type: "int", nullable: false),
                    Number = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    IssuedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    IssuedBy = table.Column<int>(type: "int", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ReversesCreditNoteId = table.Column<int>(type: "int", nullable: true),
                    Lines = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    HireNet = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    HireTax = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    ChargesNet = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    ChargesTax = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    Total = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DebitNotes", x => x.Id);
                    table.CheckConstraint("CK_DebitNotes_Amounts", "[HireNet] >= 0 AND [HireTax] >= 0 AND [ChargesNet] >= 0 AND [ChargesTax] >= 0 AND [Total] > 0 AND [Total] = [HireNet] + [HireTax] + [ChargesNet] + [ChargesTax]");
                    table.CheckConstraint("CK_DebitNotes_Json", "ISJSON([Lines]) = 1");
                    table.ForeignKey(
                        name: "FK_DebitNotes_CreditNotes_ReversesCreditNoteId",
                        column: x => x.ReversesCreditNoteId,
                        principalTable: "CreditNotes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DebitNotes_Invoices_InvoiceId",
                        column: x => x.InvoiceId,
                        principalTable: "Invoices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DebitNotes_Orders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "Orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DebitNotes_Users_IssuedBy",
                        column: x => x.IssuedBy,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_OrderEvents_Type",
                table: "OrderEvents",
                sql: "[Type] IN ('Created', 'Edited', 'Confirmed', 'CheckedOut', 'CheckedIn', 'Closed', 'Cancelled', 'DepositPaid', 'DepositRefunded', 'ChargeAdded', 'ChargeRemoved', 'PaymentTaken', 'RefundGiven', 'WrittenOff', 'CreditNoteIssued', 'DebitNoteIssued', 'CreditNoteReversed')");

            migrationBuilder.CreateIndex(
                name: "IX_DebitNotes_InvoiceId",
                table: "DebitNotes",
                column: "InvoiceId");

            migrationBuilder.CreateIndex(
                name: "IX_DebitNotes_IssuedBy",
                table: "DebitNotes",
                column: "IssuedBy");

            migrationBuilder.CreateIndex(
                name: "IX_DebitNotes_Number",
                table: "DebitNotes",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DebitNotes_OrderId",
                table: "DebitNotes",
                column: "OrderId");

            migrationBuilder.CreateIndex(
                name: "IX_DebitNotes_ReversesCreditNoteId",
                table: "DebitNotes",
                column: "ReversesCreditNoteId",
                unique: true,
                filter: "[ReversesCreditNoteId] IS NOT NULL");

            // Insert-only, as CreditNotes.
            migrationBuilder.Sql("""
                CREATE TRIGGER [DebitNotes_InsertOnly] ON [DebitNotes]
                INSTEAD OF UPDATE, DELETE
                AS
                BEGIN
                    THROW 51009, 'Debit notes are insert-only; they cannot be changed or removed.', 1;
                END
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DebitNoteCounters");

            migrationBuilder.DropTable(
                name: "DebitNotes");

            migrationBuilder.DropCheckConstraint(
                name: "CK_OrderEvents_Type",
                table: "OrderEvents");

            migrationBuilder.AddCheckConstraint(
                name: "CK_OrderEvents_Type",
                table: "OrderEvents",
                sql: "[Type] IN ('Created', 'Edited', 'Confirmed', 'CheckedOut', 'CheckedIn', 'Closed', 'Cancelled', 'DepositPaid', 'DepositRefunded', 'ChargeAdded', 'ChargeRemoved', 'PaymentTaken', 'RefundGiven', 'WrittenOff', 'CreditNoteIssued')");
        }
    }
}
