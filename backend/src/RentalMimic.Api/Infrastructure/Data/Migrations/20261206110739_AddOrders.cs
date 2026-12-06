using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RentalMimic.Api.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddOrders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateSequence(
                name: "OrderNumbers");

            migrationBuilder.CreateTable(
                name: "Orders",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Number = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    BranchId = table.Column<int>(type: "int", nullable: false),
                    CustomerId = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    PickupAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ReturnAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    PickupDate = table.Column<DateOnly>(type: "date", nullable: false),
                    ReturnDate = table.Column<DateOnly>(type: "date", nullable: false),
                    ActualPickupAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ActualReturnAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    QuoteValidUntil = table.Column<DateOnly>(type: "date", nullable: false),
                    PriceListId = table.Column<int>(type: "int", nullable: false),
                    Currency = table.Column<string>(type: "varchar(3)", unicode: false, maxLength: 3, nullable: false),
                    DiscountPercent = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: false),
                    TaxRate = table.Column<decimal>(type: "decimal(5,4)", precision: 5, scale: 4, nullable: false),
                    Gross = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    Discount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    Subtotal = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    Tax = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    Total = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    Notes = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<int>(type: "int", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedBy = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Orders", x => x.Id);
                    table.CheckConstraint("CK_Orders_Actuals", "(([Status] IN ('OnRent', 'Returned', 'Closed') AND [ActualPickupAt] IS NOT NULL) OR ([Status] NOT IN ('OnRent', 'Returned', 'Closed') AND [ActualPickupAt] IS NULL)) AND (([Status] IN ('Returned', 'Closed') AND [ActualReturnAt] IS NOT NULL AND [ActualReturnAt] > [ActualPickupAt]) OR ([Status] NOT IN ('Returned', 'Closed') AND [ActualReturnAt] IS NULL))");
                    table.CheckConstraint("CK_Orders_Period", "[ReturnAt] > [PickupAt] AND [ReturnDate] >= [PickupDate]");
                    table.CheckConstraint("CK_Orders_Rates", "[DiscountPercent] >= 0 AND [DiscountPercent] <= 100 AND [TaxRate] >= 0");
                    table.CheckConstraint("CK_Orders_Status", "[Status] IN ('Quote', 'Reserved', 'OnRent', 'Returned', 'Closed', 'Cancelled')");
                    table.CheckConstraint("CK_Orders_Totals", "[Gross] >= 0 AND [Discount] >= 0 AND [Discount] <= [Gross] AND [Tax] >= 0 AND [Subtotal] = [Gross] - [Discount] AND [Total] = [Subtotal] + [Tax]");
                    table.ForeignKey(
                        name: "FK_Orders_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Orders_Customers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "Customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Orders_PriceLists_PriceListId",
                        column: x => x.PriceListId,
                        principalTable: "PriceLists",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "OrderEvents",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    OrderId = table.Column<int>(type: "int", nullable: false),
                    Type = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    FromStatus = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: true),
                    ToStatus = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    At = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    By = table.Column<int>(type: "int", nullable: false),
                    Data = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderEvents", x => x.Id);
                    table.CheckConstraint("CK_OrderEvents_Data", "[Data] IS NULL OR ISJSON([Data]) = 1");
                    table.CheckConstraint("CK_OrderEvents_Type", "[Type] IN ('Created', 'Edited', 'Confirmed', 'CheckedOut', 'CheckedIn', 'Closed', 'Cancelled')");
                    table.ForeignKey(
                        name: "FK_OrderEvents_Orders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "Orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderEvents_Users_By",
                        column: x => x.By,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "OrderLines",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    OrderId = table.Column<int>(type: "int", nullable: false),
                    ProductId = table.Column<int>(type: "int", nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    RatesSnapshot = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    IsHalfDay = table.Column<bool>(type: "bit", nullable: false),
                    ChargeableDays = table.Column<int>(type: "int", nullable: false),
                    Breakdown = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Gross = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    Discount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    Net = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderLines", x => x.Id);
                    table.CheckConstraint("CK_OrderLines_Amounts", "[Gross] >= 0 AND [Discount] >= 0 AND [Discount] <= [Gross] AND [Net] = [Gross] - [Discount]");
                    table.CheckConstraint("CK_OrderLines_Json", "ISJSON([RatesSnapshot]) = 1 AND ISJSON([Breakdown]) = 1");
                    table.CheckConstraint("CK_OrderLines_Quantity", "[Quantity] BETWEEN 1 AND 20");
                    table.CheckConstraint("CK_OrderLines_Time", "([IsHalfDay] = 1 AND [ChargeableDays] = 0) OR ([IsHalfDay] = 0 AND [ChargeableDays] >= 1)");
                    table.ForeignKey(
                        name: "FK_OrderLines_Orders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "Orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_OrderLines_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "OrderLineAssets",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    OrderLineId = table.Column<int>(type: "int", nullable: false),
                    AssetId = table.Column<int>(type: "int", nullable: false),
                    BookingId = table.Column<int>(type: "int", nullable: false),
                    PickedUpAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ReturnedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ReturnCondition = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: true),
                    ReturnNote = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderLineAssets", x => x.Id);
                    table.CheckConstraint("CK_OrderLineAssets_Condition", "[ReturnCondition] IN ('Good', 'Damaged')");
                    table.CheckConstraint("CK_OrderLineAssets_Return", "([ReturnedAt] IS NULL AND [ReturnCondition] IS NULL) OR ([ReturnedAt] IS NOT NULL AND [PickedUpAt] IS NOT NULL AND [ReturnedAt] > [PickedUpAt] AND [ReturnCondition] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_OrderLineAssets_Assets_AssetId",
                        column: x => x.AssetId,
                        principalTable: "Assets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderLineAssets_Bookings_BookingId",
                        column: x => x.BookingId,
                        principalTable: "Bookings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderLineAssets_OrderLines_OrderLineId",
                        column: x => x.OrderLineId,
                        principalTable: "OrderLines",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_OrderEvents_By",
                table: "OrderEvents",
                column: "By");

            migrationBuilder.CreateIndex(
                name: "IX_OrderEvents_OrderId_At",
                table: "OrderEvents",
                columns: new[] { "OrderId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_OrderLineAssets_AssetId",
                table: "OrderLineAssets",
                column: "AssetId");

            migrationBuilder.CreateIndex(
                name: "IX_OrderLineAssets_BookingId",
                table: "OrderLineAssets",
                column: "BookingId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OrderLineAssets_OrderLineId_AssetId",
                table: "OrderLineAssets",
                columns: new[] { "OrderLineId", "AssetId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OrderLines_OrderId_ProductId",
                table: "OrderLines",
                columns: new[] { "OrderId", "ProductId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OrderLines_ProductId",
                table: "OrderLines",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_Orders_BranchId_Status_PickupDate",
                table: "Orders",
                columns: new[] { "BranchId", "Status", "PickupDate" });

            migrationBuilder.CreateIndex(
                name: "IX_Orders_BranchId_Status_ReturnDate",
                table: "Orders",
                columns: new[] { "BranchId", "Status", "ReturnDate" });

            migrationBuilder.CreateIndex(
                name: "IX_Orders_CustomerId_PickupDate",
                table: "Orders",
                columns: new[] { "CustomerId", "PickupDate" });

            migrationBuilder.CreateIndex(
                name: "IX_Orders_Number",
                table: "Orders",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Orders_PriceListId",
                table: "Orders",
                column: "PriceListId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OrderEvents");

            migrationBuilder.DropTable(
                name: "OrderLineAssets");

            migrationBuilder.DropTable(
                name: "OrderLines");

            migrationBuilder.DropTable(
                name: "Orders");

            migrationBuilder.DropSequence(
                name: "OrderNumbers");
        }
    }
}
