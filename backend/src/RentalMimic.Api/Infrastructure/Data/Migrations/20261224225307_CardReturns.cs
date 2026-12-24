using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RentalMimic.Api.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class CardReturns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_OrderPayments_Method",
                table: "OrderPayments");

            migrationBuilder.AddColumn<decimal>(
                name: "ReturnedToCard",
                table: "Payments",
                type: "decimal(19,2)",
                precision: 19,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddCheckConstraint(
                name: "CK_OrderPayments_Method",
                table: "OrderPayments",
                sql: "[Method] IN ('Cash', 'Card', 'BankTransfer', 'Online')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_OrderPayments_Method",
                table: "OrderPayments");

            migrationBuilder.DropColumn(
                name: "ReturnedToCard",
                table: "Payments");

            migrationBuilder.AddCheckConstraint(
                name: "CK_OrderPayments_Method",
                table: "OrderPayments",
                sql: "[Method] IN ('Cash', 'Card', 'BankTransfer')");
        }
    }
}
