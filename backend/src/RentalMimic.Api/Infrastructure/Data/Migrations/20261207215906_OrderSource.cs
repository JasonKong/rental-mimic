using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RentalMimic.Api.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class OrderSource : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Source",
                table: "Orders",
                type: "varchar(20)",
                unicode: false,
                maxLength: 20,
                nullable: false,
                defaultValue: "BackOffice");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Orders_Source",
                table: "Orders",
                sql: "[Source] IN ('BackOffice', 'Online')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Orders_Source",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "Source",
                table: "Orders");
        }
    }
}
