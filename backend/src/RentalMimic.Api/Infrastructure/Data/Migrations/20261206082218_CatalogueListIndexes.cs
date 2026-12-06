using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RentalMimic.Api.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class CatalogueListIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Products_CategoryId_Name",
                table: "Products");

            migrationBuilder.DropIndex(
                name: "IX_Products_Name",
                table: "Products");

            migrationBuilder.DropIndex(
                name: "IX_Assets_BranchId_Status",
                table: "Assets");

            migrationBuilder.CreateIndex(
                name: "IX_Products_CategoryId_Name_Sku",
                table: "Products",
                columns: new[] { "CategoryId", "Name", "Sku" });

            migrationBuilder.CreateIndex(
                name: "IX_Products_Name_Sku",
                table: "Products",
                columns: new[] { "Name", "Sku" });

            migrationBuilder.CreateIndex(
                name: "IX_Assets_BranchId_Status_AssetTag",
                table: "Assets",
                columns: new[] { "BranchId", "Status", "AssetTag" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Products_CategoryId_Name_Sku",
                table: "Products");

            migrationBuilder.DropIndex(
                name: "IX_Products_Name_Sku",
                table: "Products");

            migrationBuilder.DropIndex(
                name: "IX_Assets_BranchId_Status_AssetTag",
                table: "Assets");

            migrationBuilder.CreateIndex(
                name: "IX_Products_CategoryId_Name",
                table: "Products",
                columns: new[] { "CategoryId", "Name" });

            migrationBuilder.CreateIndex(
                name: "IX_Products_Name",
                table: "Products",
                column: "Name");

            migrationBuilder.CreateIndex(
                name: "IX_Assets_BranchId_Status",
                table: "Assets",
                columns: new[] { "BranchId", "Status" });
        }
    }
}
