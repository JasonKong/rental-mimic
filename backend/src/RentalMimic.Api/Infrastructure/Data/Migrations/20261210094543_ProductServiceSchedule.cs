using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RentalMimic.Api.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class ProductServiceSchedule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ServiceIntervalDays",
                table: "Products",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ServiceMinutes",
                table: "Products",
                type: "int",
                nullable: false,
                defaultValue: 1440);

            migrationBuilder.AddColumn<string>(
                name: "Purpose",
                table: "Bookings",
                type: "varchar(20)",
                unicode: false,
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Products_Service",
                table: "Products",
                sql: "([ServiceIntervalDays] IS NULL OR [ServiceIntervalDays] BETWEEN 1 AND 730) AND [ServiceMinutes] BETWEEN 1 AND 10080");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Bookings_Purpose",
                table: "Bookings",
                sql: "[Purpose] IS NULL OR ([Kind] = 'Maintenance' AND [Purpose] = 'Service')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Products_Service",
                table: "Products");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Bookings_Purpose",
                table: "Bookings");

            migrationBuilder.DropColumn(
                name: "ServiceIntervalDays",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "ServiceMinutes",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "Purpose",
                table: "Bookings");
        }
    }
}
