using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RentalMimic.Api.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class PaymentWebhooks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_OrderEvents_Type",
                table: "OrderEvents");

            migrationBuilder.CreateTable(
                name: "PaymentWebhookEvents",
                columns: table => new
                {
                    EventId = table.Column<string>(type: "varchar(255)", unicode: false, maxLength: 255, nullable: false),
                    Type = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                    ReceivedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PaymentWebhookEvents", x => x.EventId);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Payments_PaymentIntentId",
                table: "Payments",
                column: "PaymentIntentId",
                unique: true,
                filter: "[PaymentIntentId] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_OrderEvents_Type",
                table: "OrderEvents",
                sql: "[Type] IN ('Created', 'Edited', 'Confirmed', 'CheckedOut', 'CheckedIn', 'Closed', 'Cancelled', 'DepositPaid', 'DepositRefunded')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PaymentWebhookEvents");

            migrationBuilder.DropIndex(
                name: "IX_Payments_PaymentIntentId",
                table: "Payments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_OrderEvents_Type",
                table: "OrderEvents");

            migrationBuilder.AddCheckConstraint(
                name: "CK_OrderEvents_Type",
                table: "OrderEvents",
                sql: "[Type] IN ('Created', 'Edited', 'Confirmed', 'CheckedOut', 'CheckedIn', 'Closed', 'Cancelled')");
        }
    }
}
