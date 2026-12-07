using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RentalMimic.Api.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class CustomerPriceLists : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PriceLists_RegionId_ValidFrom",
                table: "PriceLists");

            migrationBuilder.AddColumn<int>(
                name: "CustomerId",
                table: "PriceLists",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PriceListId",
                table: "OrderLines",
                type: "int",
                nullable: false,
                defaultValue: 0);

            // Every line was priced from its order's list until now.
            migrationBuilder.Sql(
                "UPDATE l SET l.[PriceListId] = o.[PriceListId] FROM [OrderLines] AS l INNER JOIN [Orders] AS o ON o.[Id] = l.[OrderId];");

            migrationBuilder.CreateIndex(
                name: "IX_PriceLists_CustomerId_Currency_ValidFrom",
                table: "PriceLists",
                columns: new[] { "CustomerId", "Currency", "ValidFrom" },
                unique: true,
                filter: "[CustomerId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PriceLists_RegionId_ValidFrom",
                table: "PriceLists",
                columns: new[] { "RegionId", "ValidFrom" },
                unique: true,
                filter: "[CustomerId] IS NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PriceLists_Owner",
                table: "PriceLists",
                sql: "[RegionId] IS NULL OR [CustomerId] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_OrderLines_PriceListId",
                table: "OrderLines",
                column: "PriceListId");

            migrationBuilder.AddForeignKey(
                name: "FK_OrderLines_PriceLists_PriceListId",
                table: "OrderLines",
                column: "PriceListId",
                principalTable: "PriceLists",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_PriceLists_Customers_CustomerId",
                table: "PriceLists",
                column: "CustomerId",
                principalTable: "Customers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_OrderLines_PriceLists_PriceListId",
                table: "OrderLines");

            migrationBuilder.DropForeignKey(
                name: "FK_PriceLists_Customers_CustomerId",
                table: "PriceLists");

            migrationBuilder.DropIndex(
                name: "IX_PriceLists_CustomerId_Currency_ValidFrom",
                table: "PriceLists");

            migrationBuilder.DropIndex(
                name: "IX_PriceLists_RegionId_ValidFrom",
                table: "PriceLists");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PriceLists_Owner",
                table: "PriceLists");

            migrationBuilder.DropIndex(
                name: "IX_OrderLines_PriceListId",
                table: "OrderLines");

            migrationBuilder.DropColumn(
                name: "CustomerId",
                table: "PriceLists");

            migrationBuilder.DropColumn(
                name: "PriceListId",
                table: "OrderLines");

            migrationBuilder.CreateIndex(
                name: "IX_PriceLists_RegionId_ValidFrom",
                table: "PriceLists",
                columns: new[] { "RegionId", "ValidFrom" },
                unique: true);
        }
    }
}
