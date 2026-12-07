using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RentalMimic.Api.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class BoardConflicts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddCheckConstraint(
                name: "CK_Products_Turnaround",
                table: "Products",
                sql: "[TurnaroundMinutes] BETWEEN 0 AND 10080");

            migrationBuilder.CreateIndex(
                name: "IX_Orders_BranchId_Status_ActualReturnAt",
                table: "Orders",
                columns: new[] { "BranchId", "Status", "ActualReturnAt" })
                .Annotation("SqlServer:Include", new[] { "ReturnAt", "QuoteValidUntil" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Products_Turnaround",
                table: "Products");

            migrationBuilder.DropIndex(
                name: "IX_Orders_BranchId_Status_ActualReturnAt",
                table: "Orders");
        }
    }
}
