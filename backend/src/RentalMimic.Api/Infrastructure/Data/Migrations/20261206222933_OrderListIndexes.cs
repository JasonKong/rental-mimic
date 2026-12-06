using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RentalMimic.Api.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class OrderListIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_Orders_BranchId_PickupDate",
                table: "Orders",
                columns: new[] { "BranchId", "PickupDate" });

            migrationBuilder.CreateIndex(
                name: "IX_Orders_PickupDate",
                table: "Orders",
                column: "PickupDate")
                .Annotation("SqlServer:Include", new[] { "BranchId", "Status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Orders_BranchId_PickupDate",
                table: "Orders");

            migrationBuilder.DropIndex(
                name: "IX_Orders_PickupDate",
                table: "Orders");
        }
    }
}
